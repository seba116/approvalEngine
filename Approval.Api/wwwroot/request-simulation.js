// The server owns routing, eligibility, state transitions and allocation.
// Studio retains the initial input and command list for stateless simulation.
let scenarioEpoch = 0;

function exactNumber(value) {
  // A number input may contain .5 or 01. Normalize the integer part without
  // sending the significand through JavaScript's binary floating point.
  const parts = /^(-?)(\d*)(?:\.(\d+))?([eE][+-]?\d+)?$/.exec(value);
  if (!parts || !(parts[2] || parts[3])) throw Error('Enter a valid number.');
  const integer = parts[2].replace(/^0+(?=\d)/,'') || '0';
  return JSON.rawJSON(parts[1] + integer + (parts[3] ? '.' + parts[3] : '') + (parts[4] || ''));
}

function contextText(value) {
  return value == null ? '' : typeof value === 'string' ? value : JSON.stringify(value);
}

function scenarioSteps(rule) {
  const ids = (rule.workflow || []).filter(n => n.type === 'Approval').map(n => n.id);
  function visit(n) {
    if (!n) return;
    if (n.type === 'Approval') ids.push(n.id);
    n.children?.forEach(visit);
    n.decision?.branches.forEach(b => visit(b.workflow));
    visit(n.decision?.onNoMatch.workflow);
    visit(n.onAllChildrenSkipped?.workflow);
  }
  if (rule.executionDocument) visit(exactJson(rule.executionDocument).root);
  return ids;
}

function clearScenario() {
  scenarioEpoch++;
  replay = requestView = null;
  for (const id of ['requestStatus','requestHistory','requestEvidence','requestTimeline','requestComparison',
    'requestSteps','requestStep','requestBasis']) $(id).replaceChildren();
  for (const id of ['requestBasis','requestEvidence','requestTimeline','simulatedIdentity','compareSimulation','reviewSimulation'])
    $(id).hidden = true;
  requestControls();
}

function openPolicySimulation(rule,schema) {
  if (current() !== schema) {
    $('type').value = schemas.indexOf(schema);
    if ($('type').onchange() === false) return;
  }
  const control = $('simulationDraft');
  control.value = rule.status === 'Draft' ? rule.id + '/' + rule.version : '';
  control.onchange();
  studioPage(2);
  control.focus();
}

function startScenario(isolated) {
  return requestOperation(async () => {
    clearScenario();
    const epoch = scenarioEpoch;
    const {code,schemaVersion,context} = testInput();
    const input = {code,schemaVersion,context,resourceId:$('requestResource').value,
      resourceVersion:$('requestResourceVersion').value,actor:$('requestActor').value};
    if (isolated) {
      const session = {input,...simulationDraft(),commands:[],captureRefusals:true};
      const view = await api('approval-simulations','POST',session);
      if (epoch !== scenarioEpoch) return;
      session.expectedBasis = view.replay.basis;
      showRequest(view,session);
    } else {
      const view = await api('approval-requests','POST',input);
      showRequest(view);
    }
  });
}

function openHistory(verify) {
  return requestOperation(async () => {
    const id = $('requestId').value.trim();
    if (!id) throw Error('Enter a saved request ID.');
    clearScenario();
    const epoch = scenarioEpoch;
    const path = 'approval-requests/' + encodeURIComponent(id);
    const view = verify ? await api(path + '/replay','POST') : await api(path);
    if (epoch === scenarioEpoch) showRequest(view);
  });
}

const localStep = id => id?.replace(/^[\da-f]{32}\/\d+\//i,'');
const human = word => word?.replace(/([a-z])([A-Z])/g,'$1 $2');
const stepList = ids => ids.map(localStep).join(', ') || 'none';
const fallbackText = f => localStep(f.nodeId) + ' · ' + human(f.trigger) + ' → ' + f.action +
  (f.workflowId ? ' · ' + localStep(f.workflowId) : '');

function renderStepState(row,node,view) {
  const state = view.workflowStates.find(s => s.id === node.id);
  if (!state) return;
  const text = [human(state.phase),state.selection === 'NotApplicable' ? '' : human(state.selection)];
  const choice = view.routing?.decisions.find(d => d.id === node.id);
  if (choice) text.push(human(choice.mode),human(choice.outcome),localStep(choice.selectedId));
  const activation = view.routing?.fallbacks.find(f => f.nodeId === node.id);
  if (activation) text.push(human(activation.trigger) + ' → ' + activation.action);
  const label = el('div',text.filter(Boolean).join(' · '),row);
  label.className = 'step-evidence';
  label.dataset.phase = state.phase;
}

function renderRequestEvidence(view) {
  const history = view.replay?.mode === 'Historical';
  const basis = $('requestBasis');
  basis.replaceChildren();
  basis.hidden = false;
  basis.dataset.mode = history ? 'history' : replay ? 'simulation' : 'saved';
  const mode = history ? 'Verified historical replay · read only' :
    replay ? 'Isolated simulation · ' + (replay.draftId ? 'draft v' + replay.draftVersion : 'published rules') :
    'Saved request · commands are recorded';
  el('strong',mode,basis);
  el('div',view.snapshot.code + ' v' + view.snapshot.schemaVersion + ' · context revision ' +
    view.snapshot.contextRevision + ' · ' + view.snapshot.rules.map(r => r.policy.name + ' v' + r.version).join(', '),basis);
  if (history) el('p','Accepted events verified on the original snapshot. Refused attempts are outside this replay.',basis);
  const details = el('details',null,basis);
  el('summary','Frozen input and versions',details);
  el('pre',JSON.stringify({basis:view.replay?.basis,context:view.snapshot.context,origins:view.snapshot.contextProvenance,
    policies:view.snapshot.rules.map(r => ({id:r.id,version:r.version,minimumDistinctSignatures:r.minimumDistinctSignatures})),
    groups:view.snapshot.groups},null,2),details);
  $('simulatedIdentity').hidden = !replay || authenticatedSession.mode === 'Demo';
  if (!$('simulatedIdentity').hidden) {
    const picker = $('simulatedActor'), previous = picker.value;
    picker.replaceChildren();
    const actors = new Set([authenticatedSession.principalId,...Object.values(view.snapshot.groups).flat()]);
    for (const id of actors) el('option',id,picker).value = id;
    if (actors.has(previous)) picker.value = previous;
  }
  $('compareSimulation').hidden = !replay?.draftId;
  $('reviewSimulation').hidden = !allows('ManageTests') || !replay?.commands.length ||
    replay.commands.some(c => c.action === 'sign' && !c.stepId);
  $('requestComparison').replaceChildren();
  $('requestEvidence').replaceChildren();
  $('requestTimeline').replaceChildren();
  $('requestTimeline').hidden = !view.replay;
  $('requestEvidence').hidden = !view.routing;
  renderScenarioReport(view,$('requestEvidence'),$('requestTimeline'));
}

function renderScenarioReport(view,host,timeline = host) {
  const routing = view.routing;
  if (!routing) return;
  if (routing.decisions.length || routing.fallbacks.length) {
    el('h3','Routing evidence',host);
    for (const decision of routing.decisions) {
      const group = el('details',null,host);
      group.className = 'branch-proof';
      group.open = true;
      el('summary',[localStep(decision.id),human(decision.mode),human(decision.outcome),
        localStep(decision.selectedId)].filter(Boolean).join(' · '),group);
      decision.branches.forEach((b,i) => {
        const line = el('div',null,group);
        el('strong',(i+1) + ' · ' + localStep(b.id) + ' · ' + human(b.result),line);
        if (b.id === decision.selectedId) el('span',' · Selected',line);
        for (const pin of b.references) el('div',pin.name + ' v' + pin.version + ' · ' + pin.definitionId,line);
        if (b.trace.length) el('div',b.trace.map(t => t.path + ' → ' + t.result).join(' · '),line).className='muted';
      });
    }
    for (const f of routing.fallbacks) el('div',fallbackText(f),host).className='fallback-proof';
  }
  const proof = routing.approval;
  if (proof) {
    const panel = el('div',null,host);
    panel.className = 'allocation-proof';
    el('strong','Approval evidence · v' + proof.version + ' · ' + proof.ruleId,panel);
    el('div','Effective minimum ' + proof.effectiveMinimum + ' · Allocated signatures ' +
      proof.signers.length + (proof.signers.length ? ' · ' + proof.signers.join(', ') : ''),panel);
    for (const w of proof.winners) el('div',localStep(w.alternativeId) + ' → ' + localStep(w.branchId),panel);
    if (proof.automaticReason) el('div','Automatic approval · ' + human(proof.automaticReason),panel);
  }
  if (!view.replay) return;
  el('h3','Command timeline',timeline);
  for (const f of view.replay.frames) {
    const row = el('div',null,timeline);
    row.className = 'command-frame';
    row.dataset.outcome = f.accepted ? 'accepted' : 'refused';
    el('strong',['v' + f.version,f.action,localStep(f.stepId),f.duplicate?'Duplicate':'',
      f.accepted?'Accepted':'Refused',f.status].filter(Boolean).join(' · '),row);
    el('div',f.actor,row).className='muted';
    if (f.error) el('p',f.error,row);
    if (f.activeStepIds.length) el('div','Open · ' + stepList(f.activeStepIds),row);
    if (f.skippedIds.length) el('div','Skipped · ' + stepList(f.skippedIds),row);
    for (const a of f.activatedFallbacks) el('div',fallbackText(a),row).className='fallback-proof';
  }
}

// Remap only the revision component of a qualified step belonging to the
// same policy. An unrelated policy with a similar local name must never win.
function publishedCommands(commands,snapshot) {
  const versions = new Map(snapshot.rules.map(r => [r.id.replaceAll('-',''),r.version]));
  return commands.map(c => ({...c,stepId:c.stepId?.replace(/^([\da-f]{32})\/\d+\//i,(original,id) =>
    versions.has(id) ? id + '/' + versions.get(id) + '/' : original) ?? null}));
}

async function compareSimulation() {
  if (!replay?.draftId) return;
  const draft = requestView;
  const session = replay;
  const host = $('requestComparison');
  host.replaceChildren();
  const baseline = {input:session.input,commands:[],captureRefusals:true};
  const initial = await api('approval-simulations','POST',baseline);
  if (draft !== requestView) return;
  const commands = publishedCommands(session.commands,initial.snapshot);
  const published = commands.length ? await api('approval-simulations','POST',
    {...baseline,commands,expectedBasis:initial.replay.basis}) : initial;
  if (draft !== requestView) return;
  el('h3','Draft vs published · same input and attempts',host);
  const describe = f => [f.status,f.accepted?'Accepted':'Refused','open ' + stepList(f.activeStepIds),
    'selected ' + stepList(f.selectedIds),'skipped ' + stepList(f.skippedIds),
    ...f.activatedFallbacks.map(fallbackText),f.error].filter(Boolean).join(' · ');
  const row = (label,left,right) => {
    const item = el('div',null,host);
    item.className='scenario-comparison';
    item.dataset.changed=String(left!==right);
    el('strong',label + (left===right?' · Same':' · Changed'),item);
    el('div','Draft · ' + left,item);
    el('div','Published · ' + right,item);
  };
  const versions = v => v.snapshot.rules.map(r=>r.policy.name + ' v' + r.version + ' · ' + r.id).join(', ');
  row('Selected policies',versions(draft),versions(published));
  draft.replay.frames.forEach((f,i)=>row(i+' · '+f.action,describe(f),describe(published.replay.frames[i])));
  const decisions = v => v.routing.decisions.map(d => localStep(d.id) + ' · ' + human(d.mode) + ' · ' +
    d.branches.map(b => localStep(b.id) + ' ' + human(b.result)).join(', ')).join(' / ') || 'none';
  row('Branch results',decisions(draft),decisions(published));
  const allocation = v => {
    const proof = v.routing.approval;
    if (!proof) return 'none';
    return [proof.ruleId, 'minimum ' + proof.effectiveMinimum, proof.signers.join(', ') || human(proof.automaticReason),
      ...proof.winners.map(w => localStep(w.alternativeId) + ' → ' + localStep(w.branchId))].filter(Boolean).join(' · ');
  };
  row('Allocation',allocation(draft),allocation(published));
}

function reviewSimulation() {
  if (!replay || !allows('ManageTests')) return;
  if ((testActions.length || $('testName').value) && !confirm('Replace the test case currently being edited?')) return;
  $('testMode').value = 'workflow';
  $('testName').value = '';
  const expected = $('testExpected');
  if (!expected.querySelector('option[value=""]')) expected.prepend(new Option('Choose expected decision…',''));
  expected.value = '';
  const testStep = id => {
    if (!id) return '';
    const name = localStep(id);
    const matches = requestView.workflowStates.filter(s => s.id.endsWith('/' + name));
    return matches.length === 1 && !name.includes('/') ? name : id;
  };
  testActions = replay.commands.map(c=>({action:c.action,actor:c.actor,stepId:testStep(c.stepId),
    expectedStatus:'',expectedAccepted:null}));
  const draft = $('testDraft'), key = replay.draftId ? replay.draftId + '/' + replay.draftVersion : '';
  if (key && ![...draft.options].some(o => o.value === key))
    draft.add(new Option($('simulationDraft').selectedOptions[0].textContent,key));
  draft.value = key;
  studioPage(3);
  $('testName').focus();
}
