// Validation and saving share a read-only view. Neither operation replaces
// the editable tree, the selected step or any pending condition editors.
function workflowReadOnly() {
  return workflowSteps.stage !== 'Design';
}

function workflowEdited() {
  criteriaStudio.policyRevision++;
  workflowSteps.invalidate();
  $('workflowPreview').textContent = JSON.stringify({nodes:workflowRows()}, null, 2);
}

class WorkflowSteps {
  constructor() {
    this.stage = 'Design';
    this.sequence = 0;
    this.stages = ['Design','Validate','Save'];
    for (const stage of this.stages) $('workflow'+stage).onclick = () => this.go(stage);
    $('toValidation').onclick = () => this.go('Validate');
    $('backToDesign').onclick = () => this.go('Design');
    $('toSave').onclick = () => this.go('Save');
    $('checkWorkflow').onclick = () => this.inspect(false);
    $('previewRoute').onclick = () => this.inspect(true);
    $('routeContext').oninput = () => this.invalidate();
    $('workflowMinimum').oninput = e => {
      const designer = criteriaStudio.designer;
      if (designer) {
        designer.plan.minimumDistinctSignatures = e.target.valueAsNumber;
        designer.change(false);
      } else workflowEdited();
    };
  }

  attach(active) {
    this.reset();
    $('workflowStages').hidden = !active;
    // The attachment editor shares the old save button with plain workflows.
    if (active) $('savePlan').before($('saveWorkflow'));
    else $('workflowFeedback').after($('saveWorkflow'));
  }

  reset() {
    this.layout('Design');
    this.invalidate();
    $('workflowMinimum').value = '1';
    $('routeContext').value = '';
    $('reviewTree').replaceChildren();
  }

  invalidate() {
    this.sequence++;
    this.verdict = null;
    $('routeResults').replaceChildren();
    $('routeStatus').textContent = '';
    $('planSaved').textContent = '';
    this.highlight([]);
  }

  layout(stage) {
    this.stage = stage;
    for (const name of this.stages) {
      const tab = $('workflow'+name);
      if (name === stage) tab.setAttribute('aria-current','step');
      else tab.removeAttribute('aria-current');
    }
    $('policyFields').hidden = $('workflowEdit').hidden = stage !== 'Design';
    $('workflowReview').hidden = stage === 'Design';
    $('workflowInspection').hidden = $('toSave').hidden = stage !== 'Validate';
    $('savePanel').hidden = stage !== 'Save';
    $('routeSample').hidden = !allows('Simulate');
  }

  go(stage) {
    if (!directWorkflowPolicy || this.saving || stage === this.stage) return;
    this.sequence++;
    this.layout(stage);
    if (stage === 'Design') {
      this.invalidate();
      renderWorkflow();
    } else {
      this.review();
      if (stage === 'Validate' && !this.issue) this.inspect(false);
    }
    $('workflow'+stage).focus({preventScroll:true});
    $('workflowStages').scrollIntoView({block:'start'});
  }

  review() {
    const schema = current();
    const designer = criteriaStudio.designer;
    const required = schema.fields.filter(field => field.requiredInContext);
    $('contextHint').textContent = required.length ? 'Required fields · ' + required.map(f=>f.key).join(', ') : '';
    $('routeContext').placeholder = JSON.stringify(Object.fromEntries(required.map(field =>
      [field.key, field.kind === 'number' ? 0 : field.kind === 'boolean' ? false : field.options?.[0] ?? ''])));
    $('reviewName').textContent = $('name').value.trim() || 'Untitled policy';
    $('reviewScope').textContent = schema.code + ' v' + schema.version + ' · Priority ' + $('priority').value +
      ' · Minimum distinct signatures ' + $('workflowMinimum').value;
    $('reviewTree').replaceChildren();
    $('reviewEntry').textContent = '';
    this.cards = new Map();
    this.labels = new Map();
    this.issue = '';
    try {
      if (!$('workflowMinimum').validity.valid) throw Error('Enter a nonnegative whole signature minimum.');
      if (designer) designer.validate();
      else renderWorkflow();
      if ($('workflowFeedback').textContent) throw Error($('workflowFeedback').textContent);
      this.document = criteriaStudio.execution(designer ? null : workflowRoot, true);
      const {entry,root} = exactJson(this.document);
      const scope = entry ? policyCondition(entry.expression,schema) :
        policy().criteria.map(c => policyCondition({kind:'comparison',fieldKey:c.key,op:c.op,values:c.values},schema)).join(' AND ');
      $('reviewEntry').textContent = 'Entry · ' + (scope || 'All requests');
      const panel = el('div',null,$('reviewTree'));
      panel.className = 'policy-diagram';
      renderReadOnlyWorkflow(root,panel,groups,schema,(step,card) => {
        this.cards.set(step.id,card);
        if (step.label) this.labels.set(step.id,step.label);
      });
    } catch (e) {
      this.issue = e.message;
      el('p', 'Return to Design to resolve the problem.', $('reviewTree'));
      $('routeStatus').dataset.state = 'error';
      $('routeStatus').textContent = this.issue;
    }
    $('checkWorkflow').disabled = $('previewRoute').disabled = !!this.issue;
    const save = designer ? $('savePlan') : $('saveWorkflow');
    save.disabled = !!this.issue || !allows('EditPolicy');
    $('reviewIssue').textContent = this.issue;
    $('reviewCheck').textContent = this.issue ? '' : this.verdict ||
      'Not checked yet. Choose Validate to test the route before saving.';
  }

  stepName(id) {
    const label = this.labels.get(id);
    return label ? label + ' · ' + id : id;
  }

  highlight(nodes) {
    for (const card of this.cards?.values() || []) {
      card.removeAttribute('data-phase');
      card.querySelector(':scope > .preview-phase')?.remove();
    }
    for (const node of nodes) {
      const card = this.cards.get(node.id);
      if (!card) continue;
      card.dataset.phase = node.phase;
      const badge = el('span', this.words(node.phase));
      badge.className = 'preview-phase';
      card.append(badge);
    }
  }

  async save() {
    if (this.stage !== 'Save' || this.saving || this.issue) return;
    this.saving = true;
    const draft = directWorkflowPolicy;
    const designer = criteriaStudio.designer;
    const save = designer ? $('savePlan') : $('saveWorkflow');
    save.disabled = true;
    $('reviewIssue').textContent = '';
    try {
      const saved = await savePolicy(designer ? null : workflowRoot);
      if (draft !== directWorkflowPolicy) return;
      const message = 'Saved draft v' + saved.version + ' · publish from Rule versions.';
      $('planSaved').textContent = message;
      if (!designer) $('workflowFeedback').textContent = message;
      save.disabled = true;
    } catch (e) {
      if (draft === directWorkflowPolicy) {
        $('reviewIssue').textContent = e.message;
        save.disabled = false;
      }
      throw e;
    } finally { this.saving = false; }
  }

  words(text) {
    return text?.replace(/([a-z])([A-Z])/g, '$1 $2');
  }

  async inspect(preview) {
    if (this.stage !== 'Validate' || this.issue) return;
    this.invalidate();
    const ticket = this.sequence;
    const status = $('routeStatus'), results = $('routeResults');
    results.replaceChildren();
    status.dataset.state = 'pending';
    status.textContent = 'Checking routing…';
    try {
      const schema = current();
      const body = {schemaCode:schema.code, schemaVersion:schema.version, flatCriteria:policy().criteria,
        executionDocument:this.document};
      const raw = preview ? {context:$('routeContext').value.trim() || '{}'} : {};
      if (preview) {
        let context;
        try { context = JSON.parse(raw.context); }
        catch { throw Error('Enter valid JSON for the preview context.'); }
        if (!context || typeof context !== 'object' || Array.isArray(context))
          throw Error('The preview context must be a JSON object.');
      }
      const report = await api('workflows/inspect','POST',body,raw);
      if (ticket !== this.sequence) return;
      const incomplete = report.incompleteReason !== 'None';
      status.dataset.state = report.blocksPublication ? 'error' : incomplete ? 'pending' : 'ok';
      status.textContent = (report.blocksPublication ? 'Publication blocked · you can still save a draft' :
        'Checked by the server') + (incomplete ? ' · Analysis incomplete · ' + report.incompleteReason : '') +
        ' · Effective signature minimum ' + report.effectiveMinimum;
      this.verdict = status.textContent;
      if (preview) {
        this.highlight(report.nodes);
        const outcome = ['Preview',this.words(report.outcome),this.words(report.feasibility)].filter(Boolean).join(' · ');
        this.verdict += ' · ' + outcome;
        el('h4',outcome,results);
        for (const n of report.nodes) {
          const line = el('div',null,results);
          line.className = 'route-state';
          const label = this.labels.get(n.id);
          const step = button(line,this.stepName(n.id),() => {
            const card = this.cards.get(n.id);
            if (!card) return;
            card.scrollIntoView({block:'center'});
            card.tabIndex = -1;
            card.focus({preventScroll:true});
          });
          step.setAttribute('aria-label','Select step ' + n.id + (label ? ' · ' + label : ''));
          el('span',[this.words(n.phase),n.selection === 'NotApplicable' ? null : this.words(n.selection),
            n.condition && 'Condition ' + this.words(n.condition), this.words(n.decision), n.selectedId && '→ ' + n.selectedId,
            n.fallbackTrigger && this.words(n.fallbackTrigger) + ' → ' + n.fallbackAction,
            n.fallbackWorkflowId, this.words(n.errorCode)].filter(Boolean).join(' · '),line);
        }
      }
      for (const f of report.findings.filter(f => f.certainty !== 'NoIssueDetected')) {
        const row = el('details',null,results);
        row.open = true;
        row.dataset.severity = f.severity;
        el('summary',[this.words(f.kind),this.words(f.certainty),this.words(f.severity),this.stepName(f.subject),this.stepName(f.related)]
          .filter(Boolean).join(' · '),row);
        if (f.reason && f.reason !== 'None') el('p',f.reason,row);
        if (f.witness) {
          const text = JSON.stringify(f.witness);
          el('pre','Verified example · ' + text,row);
          if (allows('Simulate')) button(row,'Preview this example',() => {
            $('routeContext').value = text;
            this.inspect(true);
          });
        }
      }
    } catch (error) {
      if (ticket !== this.sequence) return;
      status.dataset.state = 'error';
      status.textContent = 'Workflow validation error · ' + error.message;
      this.verdict = status.textContent;
    }
  }
}
