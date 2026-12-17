// Bind the shared editor to the selected schema. Only Secure has a catalogue.
class CriteriaStudio {
  constructor() {
    this.epoch = 0;
    this.revisions = [];
    this.branches = [];
    this.policyRevision = 0;
    this.namedRevision = 0;
    for (const id of ['name','priority','criteria','addCriterion','tree']) {
      const changed = () => {
        $('savedCombination').textContent = '';
        if (this.designer) this.designer.change(false);
        else this.policyRevision++;
      };
      $(id).addEventListener('input', changed);
      $(id).addEventListener('click', e => { if (e.target.closest('button')) changed(); });
    }
    $('useBoolean').onclick = () => this.enableEntry();
    $('useFlat').onclick = () => {
      if (!confirm('Remove this Boolean Entry and return to the flat criteria list?')) return;
      this.entry = null;
      this.policyRevision++;
      this.showEntry();
      renderCriteria();
    };
    $('addGuard').onclick = () => {
      this.guard = this.editor($('guardEditor'), 'inFlow', 'In-Flow · First Match');
      this.policyRevision++;
      this.layout();
    };
    $('removeGuard').onclick = () => {
      if (!confirm('Remove this workflow condition?')) return;
      this.guard = null;
      this.policyRevision++;
      $('guardEditor').replaceChildren();
      this.layout();
    };
    $('newCriteria').onclick = () => {
      if (this.canReplaceNamed()) this.openNamed();
    };
    window.addEventListener('beforeunload', e => {
      if (!this.policyRevision && !this.namedRevision) return;
      e.preventDefault();
      e.returnValue = true;
    });
  }

  get available() {
    return authenticatedSession?.mode === 'Secure' && allows('ReadPolicy');
  }

  get canEdit() {
    return this.available && this.grants && allows('EditPolicy');
  }

  get canDesign() {
    return authenticatedSession?.mode === 'Demo' ? !!this.grants : this.canEdit;
  }

  canReplaceNamed() {
    return !this.namedRevision || confirm('Discard unsaved reusable criteria?');
  }

  canReplacePolicy() {
    return !this.policyRevision || confirm('Discard unsaved policy changes?');
  }

  leaveTenant() {
    if ((this.policyRevision || this.namedRevision) && !confirm('Discard all unsaved policy and criteria changes?')) return false;
    this.policyRevision = this.namedRevision = 0;
    return true;
  }

  async connect() {
    const schema = current();
    this.index = $('type').value;
    const demo = authenticatedSession?.mode === 'Demo';
    if (!demo && !this.available) return;
    if (this.connected && this.schema?.code === schema?.code && this.schema?.version === schema?.version &&
        (!demo || JSON.stringify(this.schema?.fields) === JSON.stringify(schema?.fields))) return;
    const token = ++this.epoch;
    this.connected = false;
    this.schema = schema;
    this.grants = null;
    this.reset();
    this.openNamed();
    this.layout();
    $('criteriaSetup').replaceChildren();
    $('criteriaCatalogue').replaceChildren();
    $('criteriaAvailability').textContent = 'Loading criteria…';
    const query = schema && new URLSearchParams({schemaCode:schema.code, schemaVersion:schema.version});
    const [revisions, grants] = await Promise.all([
      demo ? [] : api('criteria'),
      schema ? api('criteria/permissions?' + query).catch(e => {
        if (e.status === 404) return null;
        throw e;
      }) : null
    ]);
    if (this.epoch !== token) return;
    this.grants = schema?.fields.length ? grants?.permissions : null;
    this.revisions = revisions;
    this.connected = true;
    if (demo) {
      this.layout();
      if (directWorkflowPolicy && !this.designer) renderWorkflow();
      return;
    }
    this.catalogue();
    $('criteriaAvailability').textContent = this.grants ?
      'Definitions are immutable. Saving creates a new revision. A different checker publishes it.' :
      schema ? 'This schema version needs V2 operator permissions.' : 'Select a schema to edit expressions.';
    if (!this.grants && schema && allows('ManageSchema')) this.setup(schema);
    this.layout();
  }

  setup(schema) {
    const form = $('criteriaSetup');
    el('h3', 'Configure Boolean operators', form);
    el('p', 'This freezes the schema version. Choose the permitted operators for each field.', form);
    const rows = schema.fields.map(f => {
      const row = el('fieldset', null, form);
      el('legend', (f.label || f.key) + ' · ' + f.kind, row);
      const operators = ['EQ','NE','IN','NOT_IN'];
      if (f.kind !== 'boolean') operators.push('GT','GTE','LT','LTE','BETWEEN','NOT_BETWEEN');
      for (const op of operators) {
        const label = el('label', null, row);
        const box = el('input', null, label);
        box.type = 'checkbox';
        box.value = op;
        label.append(op);
      }
      return [f.key, row];
    });
    button(form, 'Set V2 permissions', () => run(async () => {
      const permissions = Object.fromEntries(rows.map(([key,row]) =>
        [key, [...row.querySelectorAll(':checked')].map(c => c.value)]).filter(([,ops]) => ops.length));
      if (!Object.keys(permissions).length) throw Error('Choose at least one operator.');
      if (!confirm('Freeze ' + schema.code + ' v' + schema.version + ' and its Boolean operator permissions?')) return;
      await api('criteria/permissions', 'PUT', {schemaCode:schema.code, schemaVersion:schema.version, permissions});
      if (this.schema === schema) {
        this.connected = false;
        await this.connect();
      }
    }));
  }

  get published() {
    return this.revisions.filter(r => r.schemaCode === this.schema?.code && r.status === 'Published');
  }

  editor(host, usage, title, document, changed = () => { this.policyRevision++; this.designer?.invalidate(); preview(); }) {
    return new CriteriaEditor(el('div', null, host), {
      schema:this.schema, grants:this.grants, revisions:this.published, usage, title,
      document:document || criterionDocument(criterionLeaf(this.schema, this.grants)), changed
    });
  }

  catalogue() {
    const host = $('criteriaCatalogue');
    host.replaceChildren();
    const rows = this.revisions.filter(r => !this.schema || r.schemaCode === this.schema.code);
    if (!rows.length) el('p', 'No saved definitions for this schema.', host);
    for (const r of rows) {
      const row = el('div', null, host);
      row.className = 'criteria-version';
      el('strong', r.name + ' · v' + r.version, row);
      const badge = el('span', r.status, row);
      badge.className = 'policy-status';
      badge.dataset.status = r.status;
      el('span', r.schemaCode + ' v' + r.schemaVersion, row);
      const details = el('details', null, row);
      el('summary', 'Inspect definition', details);
      el('p', r.definitionId + ' · maker ' + r.makerPrincipalId, details);
      const path = 'criteria/' + r.definitionId + '/' + r.version;
      details.ontoggle = () => {
        if (!details.open || details.querySelector('pre')) return;
        run(async () => el('pre', JSON.stringify((await api(path)).document, null, 2), details));
      };
      if (this.canEdit) button(row, 'Open as new version', () => run(async () => {
        const epoch = this.epoch, revision = this.namedRevision;
        if (!this.canReplaceNamed()) return;
        const saved = await api(path);
        if (epoch === this.epoch && revision === this.namedRevision) this.openNamed(saved);
      }));
      if (r.status === 'Draft' && allows('PublishPolicy') && r.makerPrincipalId !== authenticatedSession.principalId) {
        button(row, 'Publish definition', () => run(async () => {
          if (!confirm('Publish ' + r.name + ' v' + r.version + '?')) return;
          const saved = await api(path + '/publish', 'POST');
          Object.assign(r, saved);
          this.catalogue();
          this.updatePins();
        }));
      }
    }
  }

  updatePins() {
    for (const editor of [this.named, this.entry, this.guard, ...this.branches.map(b => b.editor)]) {
      if (!editor) continue;
      editor.revisions = this.published;
      if (!editor.tree.hidden) editor.draw();
    }
  }

  openNamed(saved) {
    this.namedRevision = 0;
    this.named = null;
    const host = $('criteriaDraft');
    host.replaceChildren();
    if (!this.canEdit) return;
    const schema = this.schema;
    const name = input(el('label', 'Definition name', host), saved?.name, () => this.namedRevision++);
    name.maxLength = 256;
    const title = saved ? 'New revision from v' + saved.version : 'New reusable condition';
    this.named = this.editor(host, 'inFlow', title, saved?.document, () => this.namedRevision++);
    const save = button(host, 'Save criteria draft', () => run(async () => {
      const epoch = this.epoch, revision = this.namedRevision, editor = this.named;
      save.disabled = true;
      try {
        const result = await api('criteria/drafts', 'POST', {
          definitionId:saved?.definitionId, name:name.value, schemaCode:schema.code,
          schemaVersion:schema.version, document:editor.value()
        });
        if (epoch !== this.epoch) return;
        this.revisions.push(result);
        this.catalogue();
        if (this.named === editor && revision === this.namedRevision) {
          this.openNamed(result);
          el('p', 'Saved draft v' + result.version, host).setAttribute('role','status');
        }
      } finally { save.disabled = false; }
    }));
    name.focus();
  }

  reset() {
    workflowSteps.reset();
    this.designer?.dispose();
    this.designer = null;
    this.policyRevision = 0;
    this.entry = this.guard = this.plan = null;
    this.branches = [];
    for (const id of ['entryEditor','guardEditor','branchEditors']) $(id).replaceChildren();
    this.showEntry();
    this.layout();
  }

  layout() {
    const edit = !!this.canEdit;
    $('newCriteria').hidden = !edit;
    $('useBoolean').hidden = !edit || !!this.entry;
    $('addGuard').hidden = !edit || !directWorkflowPolicy || !!this.guard || !!this.plan?.root;
    $('guardBox').hidden = !this.guard || !directWorkflowPolicy;
    $('advancedWorkflow').hidden = !this.plan?.root;
    $('saveWorkflow').hidden = !!this.designer;
    $('savePlan').hidden = !this.designer;
    $('simplePolicyMode').disabled = !!this.plan?.root || !!this.guard;
    $('expandDesigner').hidden = !directWorkflowPolicy;
  }

  get routingAvailable() {
    return this.canDesign && allows('ReadGroup') && directWorkflowPolicy && !this.designer;
  }

  startDesigner(wrapId, fallback) {
    if (!this.routingAvailable) return;
    run(() => {
      // Preserve the existing direct workflow, including an optional single guard.
      const minimum = $('workflowMinimum').value;
      const document = this.execution(workflowRoot, true);
      this.plan = exactJson(document);
      this.guard = null;
      $('guardEditor').replaceChildren();
      this.designer = new DecisionDesigner(this);
      // Preserve unfinished number input when switching to a conditional tree.
      $('workflowMinimum').value = minimum;
      this.layout();
      this.policyRevision++;
      this.designer.render();
      if (wrapId) this.designer.wrap(wrapId, 'Decision');
      if (fallback) {
        const {id,kind} = fallback;
        const group = this.designer.rows.get(id).node;
        group.onAllChildrenSkipped = kind === 'Workflow' ?
          {kind,workflow:this.designer.create('Approval')} : {kind};
        this.designer.selected = id;
        this.designer.change();
      }
    });
  }

  showEntry() {
    this.designer?.invalidate();
    for (const id of ['criteria','addCriterion']) $(id).hidden = !!this.entry;
    $('useFlat').hidden = !this.entry;
    $('entryTitle').textContent = this.entry ? '2 · When? — Boolean Entry' : '2 · When? — Matching criteria (AND)';
    if (!this.entry) $('entryEditor').replaceChildren();
    this.layout();
  }

  enableEntry(document) {
    if (!document) {
      if (criteria.length && !confirm('Convert flat AND criteria to V2? Check permissions and optional fields before saving.')) return;
      document = criterionDocument(criteria.length ? {kind:'and', children:criteria.map(c =>
        ({kind:'comparison',fieldKey:c.key,op:c.op,values:c.values.length ? [...c.values] : [null]}))} :
        criterionLeaf(this.schema, this.grants));
      this.policyRevision++;
    }
    this.entry = this.editor($('entryEditor'), 'entry', 'Entry condition', document);
    this.showEntry();
    preview();
  }

  load(plan) {
    this.reset();
    this.plan = plan;
    if (plan.entry) this.enableEntry(plan.entry);
    if (plan.root) {
      directWorkflowPolicy = {};
      setPolicyMode(true);
      this.designer = new DecisionDesigner(this);
      this.designer.render();
    }
    this.layout();
  }

  execution(workflow, force = false) {
    const minimum = $('workflowMinimum').valueAsNumber;
    const hasLabel = n => !!n.label || n.children?.some(hasLabel);
    // Keep the existing wire format for plain, unlabeled, single-minimum workflows.
    if (!force && !this.entry && !this.guard && !this.plan &&
        (!workflow || (minimum === 1 && !hasLabel(workflow)))) return undefined;
    const plan = {...this.plan, version:1};
    if (workflow && !plan.root && minimum !== 1) plan.minimumDistinctSignatures = minimum;
    if (this.entry) plan.entry = this.entry.value();
    else delete plan.entry;
    for (const {branch,editor} of this.branches) branch.condition = editor.value();
    if (workflow && !plan.root) {
      const step = n => ({id:n.id, label:n.label, type:n.type,
        ...(n.type === 'Approval' ? {requirement:n.requirement} : {children:n.children.map(step)})});
      const root = step(workflow);
      plan.root = this.guard ? {id:'entry-gate',type:'Decision',decision:{
        mode:'FirstMatch',branches:[{condition:this.guard.value(),workflow:root}],onNoMatch:{kind:'Error'}
      }} : root;
    }
    return JSON.stringify(plan);
  }
}
