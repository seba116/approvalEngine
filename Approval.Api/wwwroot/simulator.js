// Configuration and test cases share typed context fields. Only the simulator
// opens a run, and persisting a request is always an explicit mode choice.
class Simulator {
  constructor() {
    this.saved = false;
    this.signers = new SignerPicker($('signerPicker'), {
      label:'Signers', multiple:true, onChange:() => { simulationRequest++; clearDecision(); }
    });
    this.target = new SignatureTarget();
    for (const [id,icon] of Object.entries({
      simulationMode:'flask', savedRequests:'save', schemaInputsTitle:'layers', resourceHeading:'policy',
      startSimulation:'play', startRequest:'plus', loadRequest:'repeat', replayHistory:'check',
      combinationHeading:'people', commandHeading:'people', simulate:'approve',
      progressHeading:'workflow', auditHeading:'list', editSimple:'edit', editRequest:'edit'
    })) $(id).prepend(studioIcon(icon, id.endsWith('Heading') ? 21 : 18));
    $('retryPreview').onclick = () => this.suggestMode();
    $('savedRequests').onclick = () => this.setSaved(true);
    $('simulationMode').onclick = () => this.setSaved(false);
    $('editRequest').onclick = $('editSimple').onclick = () => {
      $('simulationInputs').scrollIntoView({block:'start'});
      $('context').querySelector('[data-key]')?.focus({preventScroll:true});
    };
    $('context').addEventListener('input', () => {
      clearScenario();
      this.suggestMode();
    });
    for (const id of ['requestId','requestResource','requestResourceVersion']) {
      $(id).addEventListener('input', () => {
        if (requestView || requestBusy) clearScenario();
        requestControls();
      });
    }
  }

  pageChanged(index) {
    this.page = index;
    document.body.classList.toggle('simulator-page', index === 2);
    if (index === 2) $('simulationInputs').before($('flowSelector'));
    this.render();
    if (index === 2 && !requestView && !this.simple) this.suggestMode();
  }

  setSaved(saved) {
    if (this.saved === saved) return;
    this.saved = saved;
    clearScenario();
    this.suggestMode();
  }

  configure(preferred) {
    const schema = current();
    const {draftId,draftVersion} = simulationDraft();
    if (draftId || preferred) this.saved = false;
    const candidates = ruleRows.filter(r => r.code === schema.code && r.schemaVersion === schema.version &&
      (r.id === draftId ? r.version === draftVersion : r.status === 'Published'));
    const workflow = rule => !!(rule.workflow?.length || (rule.executionDocument && exactJson(rule.executionDocument).root));
    const selected = preferred || candidates.find(r => r.id === draftId);
    this.mixed = (candidates.some(workflow) && !candidates.every(workflow)) || !allows('ReadPolicy') || !allows('ReadGroup');
    this.hint = selected ? workflow(selected) : this.mixed ? null : candidates.some(workflow);
    this.workflow = this.hint;
    this.signers.setOptions(Object.values(groups).flat());
    this.signers.setSelection([]);
    this.simple = false;
    simulationRequest++;
    clearDecision();
    $('simulationScope').textContent = (draftId ? 'Testing draft v' + draftVersion + ' with published rules' : 'Published rules') +
      ' for ' + schema.code + ' v' + schema.version;
    this.render();
  }

  // With mixed candidates (including ties), only the engine knows which
  // policies match. Probe a detached start after the required fields are filled.
  suggestMode() {
    this.cancelPreview();
    this.workflow = this.hint;
    $('simulationError').textContent = '';
    if (this.page === 2 && this.mixed && !this.saved && allows('Simulate') &&
        !$('context').querySelector(':invalid')) {
      this.checking = true;
      const preview = this.preview = setTimeout(async () => {
        try {
          const session = scenarioInput();
          session.input.resourceId = 'preview';
          session.input.resourceVersion = '1';
          const view = await api('approval-simulations','POST',session);
          if (preview !== this.preview) return;
          this.workflow = !!view.workflows?.length;
          if (!allows('ReadGroup')) this.signers.setOptions(Object.values(view.snapshot.groups).flat());
        } catch (error) {
          if (preview !== this.preview) return;
          // No match is still an explainable denial in the combination evaluator.
          if (error.status === 400 && error.message.includes('No matching policy')) this.workflow = !!this.hint;
          else {
            this.checkFailed = true;
            $('simulationError').textContent = error.message;
          }
        } finally {
          if (preview === this.preview) {
            this.checking = false;
            requestControls();
          }
        }
      }, 250);
    }
    requestControls();
  }

  cancelPreview() {
    clearTimeout(this.preview);
    this.preview = null;
    this.checking = this.checkFailed = false;
  }

  reset() {
    this.cancelPreview();
    this.simple = false;
    this.target.reset();
    simulationRequest++;
    clearDecision();
    $('commandError').textContent = $('simulationError').textContent = '';
  }

  render() {
    const test = this.page === 3;
    const saved = this.saved, request = saved || this.workflow || !!requestView;
    $('simulationTitle').textContent = test ? 'Test inputs' : saved ? 'Approval requests' :
      request ? 'Approval request simulator' : this.workflow == null ? 'Policy simulator' : 'Approval simulator';
    $('simulationModes').hidden = test;
    $('simulationMode').setAttribute('aria-pressed',String(!saved));
    $('savedRequests').setAttribute('aria-pressed',String(saved));
    $('savedRequests').disabled = !!$('simulationDraft').value || requestBusy;
    $('simulationMode').disabled = requestBusy;
    $('simConfig').hidden = test || saved;
    $('simulationScope').hidden = test;
    $('requestMetadata').hidden = test || !request;
    $('requestInitiator').hidden = !saved;
    $('requestLookup').hidden = !saved;
    $('simulationStart').hidden = test;
    $('retryPreview').hidden = test || !this.checkFailed;
    $('startRequest').hidden = !saved;
    $('startSimulation').hidden = saved;
    $('startHelp').textContent = saved ? 'Starting a request saves it and records its commands.' :
      this.checking ? 'Checking which policies apply…' :
      request ? 'This simulation is temporary. The request and its audit history are not saved.' :
      'Simulations do not create or change saved requests.';
    $('simpleRun').hidden = !test && !this.simple;
    $('editSimple').hidden = $('simulate').hidden = test;
    $('requestRun').hidden = this.page !== 2 || !requestView;
  }

  start() {
    const invalid = [...$('simulationInputs').querySelectorAll('input:invalid, select:invalid')]
      .find(control => !control.closest('[hidden]'));
    if (invalid) return invalid.reportValidity();
    if (this.saved || this.workflow) return startScenario(!this.saved);
    clearScenario();
    this.simple = true;
    this.render();
    this.focusRun('simpleRun', 'signerPicker-input');
  }

  focusRun(card, field) {
    if (this.page !== 2) return;
    $(card).scrollIntoView({block:'start'});
    $(field).focus({preventScroll:true});
  }
}

// Give a hint using frozen memberships, never an authorization decision.
// Ineligible attempts are still available for testing refusal paths.
class SignatureTarget {
  constructor() {
    this.signer = new SignerPicker($('requestSigner'), {label:'Signer', onChange:() => this.suggest()});
    $('requestStep').onchange = () => { this.explicit = true; this.describe(); };
    $('requestAction').onchange = () => this.describe();
  }

  reset() {
    this.signer.setSelection([]);
    $('requestAction').value = 'sign';
    $('stepImpact').textContent = '';
  }

  bind(view) {
    this.explicit = false;
    const {groups,rules} = view.snapshot;
    const names = new Set(Object.values(groups).flat());
    this.targets = new Map();
    const members = node => {
      if (!node) return [];
      if (node.type.toUpperCase() === 'USER') {
        names.add(node.target);
        return [node.target];
      }
      return node.children?.length ? node.children.flatMap(members) : groups[node.target] || [];
    };
    const roots = view.workflows || [];
    const unordered = rules.filter(rule => !roots.some(root =>
      root.id.startsWith(rule.id.replaceAll('-','') + '/' + rule.version + '/')));
    if (unordered.length) this.targets.set('', unordered.flatMap(r => members(r.policy.expression)));
    const visit = node => {
      if (node.type === 'Approval') this.targets.set(node.id, members(node.requirement));
      node.children?.forEach(visit);
    };
    roots.forEach(visit);
    const empty = $('requestStep').options[0];
    if (!unordered.length) {
      empty.textContent = view.activeStepIds.length ? 'Select an open step' : 'No open steps';
      empty.disabled = true;
    }
    const identity = authenticatedSession.principalId || replay?.input.actor || $('requestActor').value;
    if (identity) names.add(identity);
    this.signer.setOptions([...names]);
    this.locked = authenticatedSession.mode === 'Secure' && !replay;
    if (this.locked || (!replay && !this.actor && identity)) this.signer.setSelection([identity]);
    this.suggest();
  }

  get actor() { return this.signer.getSelection()[0]; }

  suggest() {
    if (!requestView) return;
    const picker = $('requestStep');
    const active = requestView.activeStepIds;
    const choices = [...this.targets].filter(([id, members]) =>
      (!id || active.includes(id)) && members.includes(this.actor) &&
      !requestView.events.some(e => e.action === 'sign' && e.actor === this.actor && (e.stepId || '') === id));
    if (!choices.some(([id]) => id === picker.value)) this.explicit = false;
    if (!this.explicit) {
      if (choices.length === 1) picker.value = choices[0][0];
      else if (active.length === 1 && !this.targets.has('')) picker.value = active[0];
      else if (active.length && this.targets.has('')) picker.selectedIndex = -1;
      else picker.value = '';
    }
    this.describe();
  }

  describe() {
    if (!requestView) return;
    const step = $('requestStep'), id = step.value, action = $('requestAction').value;
    const targeted = action === 'sign' || action === 'reject';
    const label = id ? localStep(id) : 'the unordered policy';
    let hint = '';
    if (requestView.replay?.mode === 'Historical') hint = 'This replay is read-only.';
    else if (!['Pending','InProgress'].includes(requestView.status)) hint = 'This request is closed.';
    else if (!this.actor) hint = 'Choose a signer to see which step they can sign.';
    else if (!targeted) hint = 'This command applies to the whole request.';
    else if (step.selectedIndex < 0 || !this.targets.has(id)) hint = 'Choose an open step for this signer.';
    else if (action === 'reject') hint = 'Reject closes the entire request, including all open steps.';
    else if (!this.targets.get(id).includes(this.actor)) hint = this.actor + ' is not eligible for ' + label + '.';
    else if (action === 'sign' && requestView.events.some(e => e.action === 'sign' && e.actor === this.actor && (e.stepId || '') === id))
      hint = this.actor + ' has already signed ' + label + '.';
    else hint = this.actor + ' will sign ' + label + '.';
    $('stepImpact').textContent = hint;
    for (const row of $('requestSteps').querySelectorAll('[data-step]'))
      row.classList.toggle('selected', targeted && row.dataset.step === id);
    requestControls();
  }
}
