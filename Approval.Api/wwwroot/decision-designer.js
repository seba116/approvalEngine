// Edit the versioned execution document in place. A branch owns both its
// condition editor and its workflow even when moved to a new ordinal position.
class DecisionDesigner {
  constructor(studio) {
    this.studio = studio;
    this.plan = studio.plan;
    this.selected = this.plan.root.id;
    this.editors = new WeakMap();
    this.sequence = 0;
    this.counter = 0;
    this.help = $('paletteHelp').textContent;
    $('workflowEditor').classList.add('routing');
    $('workflowEnd').textContent = 'Check completion';
    $('workflowMinimum').value = this.plan.minimumDistinctSignatures ?? 1;
    $('workflowMinimum').oninput = e => {
      this.plan.minimumDistinctSignatures = e.target.valueAsNumber;
      this.change(false);
    };
    $('routeSample').hidden = !allows('Simulate');
    $('routeContext').value = '';
    $('routeContext').oninput = () => this.invalidate();
    $('checkWorkflow').onclick = () => this.inspect(false);
    $('previewRoute').onclick = () => this.inspect(true);
    this.invalidate();
  }

  dispose() {
    this.sequence++;
    $('paletteHelp').textContent = this.help;
    $('workflowEditor').classList.remove('routing');
    $('workflowEnd').textContent = 'Approve';
    $('studioProperties').oninput = null;
    for (const id of ['studioPalette','studioProperties','workflowTree','workflowFeedback','workflowPreview','routeResults','planSaved'])
      $(id).replaceChildren();
    $('routeContext').value = '';
    $('routeContext').oninput = $('workflowMinimum').oninput = null;
    $('checkWorkflow').onclick = $('previewRoute').onclick = null;
  }

  change(redraw = true) {
    this.studio.policyRevision++;
    if (redraw) this.render();
    this.invalidate();
  }

  invalidate() {
    this.sequence++;
    $('routeResults').replaceChildren();
    $('routeStatus').textContent = 'Validate the current workflow to check routing.';
    $('routeStatus').dataset.state = 'pending';
    $('planSaved').textContent = '';
    if (this.rows) this.validate();
  }

  id() {
    let candidate;
    do candidate = 'step-' + ++this.counter;
    while (this.rows.has(candidate));
    return candidate;
  }

  create(type, child) {
    const id = this.id();
    if (type === 'Approval') return {id,type,requirement:defaultWorkflowRequirement()};
    const workflow = child || this.create('Approval');
    if (type === 'Decision') return {id,type,decision:{mode:'FirstMatch',branches:[{workflow}]}};
    return {id,type,children:[workflow]};
  }

  wrap(id, type) {
    const row = this.rows.get(id);
    const wrapper = this.create(type, row.node);
    row.replace(wrapper);
    this.selected = wrapper.id;
    this.change();
    this.focus();
  }

  add(parent, type) {
    const workflow = this.create(type);
    if (parent.decision) parent.decision.branches.push({workflow});
    else parent.children.push(workflow);
    this.selected = workflow.id;
    this.change();
    this.focus();
  }

  focus() {
    this.rows.get(this.selected).heading.focus();
  }

  render() {
    this.rows = new Map();
    const host = $('workflowTree');
    host.replaceChildren();
    this.studio.branches = [];
    this.draw(host, this.plan.root, root => this.plan.root = root, 0);
    // Reuse editor instances and their unapplied source text across redraws.
    $('branchEditors').replaceChildren(...this.studio.branches.map(b => b.editor.host));
    const selected = this.rows.get(this.selected);
    this.palette(selected);
    this.properties(selected);
    this.validate();
  }

  draw(host, node, replace, depth, position) {
    const card = el('div', null, host);
    card.className = 'workflow-block' + (this.selected === node.id ? ' selected' : '');
    card.dataset.kind = node.type;
    const heading = button(card, node.type + ' · ' + node.id, () => {
      this.selected = node.id;
      this.render();
      this.focus();
    });
    heading.className = 'workflow-heading';
    heading.setAttribute('aria-pressed', String(node.id === this.selected));
    this.rows.set(node.id, {node,replace,depth,position,heading});

    if (node.type === 'Approval') {
      el('div', expressionLabel(node.requirement), card).className = 'muted';
      signatureDiagram(node.requirement, card, groups);
      return;
    }
    const route = node.decision;
    if (route) el('strong', this.words(route.mode), card).className = 'route-mode';
    const children = el('div', null, card);
    children.className = 'workflow-children';
    const items = route ? route.branches : node.children;
    items.forEach((item, index) => {
      const position = {parent:node,items,index};
      if (!route) {
        if (index && node.type === 'Sequence') el('div', '↓', children).className = 'workflow-arrow';
        this.draw(children, item, child => items[index] = child, depth + 1, position);
        return;
      }
      const title = node.id + ' · ' + route.mode + ' · branch ' + (index + 1) + ' → ' + item.workflow.id;
      let editor = this.editors.get(item);
      if (!editor) {
        editor = this.studio.editor($('branchEditors'), 'inFlow', title, item.condition, () => this.change(false));
        this.editors.set(item, editor);
        button(editor.host, 'Back to ' + node.id, () => this.rows.get(node.id).heading.click());
      }
      editor.host.querySelector('strong').textContent = title;
      editor.host.setAttribute('aria-label', title);
      this.studio.branches.push({branch:item,editor});
      const line = el('div', null, children);
      line.className = 'route-condition';
      const edit = button(line, 'Branch ' + (index + 1) + ' · Edit condition', () => {
        editor.host.scrollIntoView({block:'center'});
        (editor.tree.hidden ? editor.text : editor.tree.querySelector('select')).focus();
      });
      edit.setAttribute('aria-label','Edit condition ' + (index + 1) + ' of ' + node.id);
      position.summary = el('span', null, line);
      position.editor = editor;
      this.draw(children, item.workflow, child => item.workflow = child, depth + 1, position);
    });
    const action = route ? route.onNoMatch : node.onAllChildrenSkipped;
    const fallback = el('div', null, card);
    fallback.className = 'route-fallback';
    el('strong', route ? 'On No Match' : 'On All Children Skipped', fallback);
    el('span', action?.kind || (route ? 'Choose an action' : 'Unset'), fallback);
    if (action?.workflow)
      this.draw(fallback, action.workflow, child => action.workflow = child, depth + 1);
  }

  palette({node,depth}) {
    const palette = $('studioPalette');
    palette.replaceChildren();
    const wrap = node.type === 'Approval';
    $('paletteHelp').textContent = wrap ? 'Wrap this approval in a new step. Its ID and signature rule stay the same.' :
      node.decision ? 'Add a branch with its own condition and workflow.' : 'Add a child to the selected group.';
    for (const type of ['Approval','Sequence','Parallel','Alternative','Decision']) {
      const b = button(palette, type, () => wrap ? this.wrap(node.id, type) : this.add(node, type));
      b.className = 'palette-item';
      b.disabled = (wrap && type === 'Approval') || depth >= 8 ||
        (!wrap && (node.decision?.branches || node.children).length >= 12) ||
        (type === 'Decision' && !this.studio.canDesign);
    }
  }

  properties({node,position,depth}) {
    const host = $('studioProperties');
    host.replaceChildren();
    host.oninput = null;
    el('strong',node.type + ' · ' + node.id,host);
    const route = node.decision;
    if (route) {
      const strategy = select(el('label','Strategy',host), ['FirstMatch','ExclusiveMatch'], route.mode, mode => {
        route.mode = mode;
        this.change();
        $('studioProperties').querySelector('select').focus();
      });
      for (const option of strategy.options) option.textContent = this.words(option.value);
      el('p', route.mode === 'FirstMatch' ?
        'The first true branch wins. Earlier branches take priority. An unknown result stops routing.' :
        'Exactly one branch may match. Multiple matches are ambiguous and stop routing.', host).className = 'muted';
      this.fallback(host, route, 'onNoMatch', 'On No Match');
      button(host,'Add branch', () => this.add(node,'Approval')).disabled = route.branches.length >= 12 || depth >= 8;
    } else if (node.type === 'Approval') {
      el('p','Signature requirement',host);
      renderSignatureCombination(node.requirement,host,{
        redraw:() => this.change(), changed:() => this.change(),
        addLabel:'Add requirement',removeLabel:'Remove requirement'
      });
      host.oninput = e => { if (e.target.type === 'number') this.change(false); };
    } else {
      select(el('label','Group type',host), ['Sequence','Parallel','Alternative'], node.type, type => {
        node.type = type;
        this.change();
      });
      this.fallback(host, node, 'onAllChildrenSkipped', 'On All Children Skipped');
    }
    if (node.type !== 'Approval') {
      const group = select(el('label','Wrap selected step',host), ['','Sequence','Parallel','Alternative','Decision'], '', type => {
        if (type) this.wrap(node.id, type);
      });
      group.options[0].textContent = 'Choose a parent…';
      group.options[4].disabled = !this.studio.canDesign;
    }
    if (position) this.order(host, position);
    if ((route?.branches || node.children)?.length === 1) {
      button(host, 'Keep only child', () => {
        if (!confirm('Remove this parent, its condition and fallback, keeping only the child workflow?')) return;
        const child = route ? route.branches[0].workflow : node.children[0];
        this.rows.get(node.id).replace(child);
        this.selected = child.id;
        this.change();
        this.focus();
      });
    }
  }

  order(host, {parent,items,index}) {
    const label = parent.decision ? 'branch' : 'step';
    el('p', this.words(parent.type) + ' · ' + label + ' ' + (index + 1) + ' of ' + items.length, host);
    const move = delta => {
      const target = index + delta;
      [items[index],items[target]] = [items[target],items[index]];
      this.change();
      this.focus();
    };
    button(host, 'Move up', () => move(-1)).disabled = index === 0;
    button(host, 'Move down', () => move(1)).disabled = index === items.length - 1;
    button(host, 'Remove ' + label, () => {
      if (!confirm('Remove this ' + label + ' and its entire subworkflow?')) return;
      items.splice(index,1);
      this.selected = parent.id;
      this.change();
      this.focus();
    }).disabled = items.length === 1;
  }

  fallback(host, owner, key, label) {
    const action = owner[key];
    const decision = key === 'onNoMatch';
    const picker = select(el('label',label,host), ['','Workflow','Skip','Error'], action?.kind || '', kind => {
      if (action?.workflow && !confirm('Remove this dedicated fallback workflow and its conditions?')) {
        picker.value = action.kind;
        return;
      }
      if (!kind) delete owner[key];
      else owner[key] = kind === 'Workflow' ? {kind,workflow:this.create('Approval')} : {kind};
      this.change();
      $('studioProperties').querySelector('[data-fallback]').focus();
    });
    picker.dataset.fallback = key;
    picker.options[0].textContent = decision ? 'Choose an action…' : 'Unset';
    const trigger = decision ? 'Only when all conditions are false. ' : 'Only when every normal child skips. ';
    const explanation = {
      Workflow:'Run the dedicated fallback once. Select it on the canvas to edit.',
      Skip:'Skip this step without granting approval or adding a signature.',
      Error:'Stop with a routing error.'
    };
    el('p', trigger + (explanation[action?.kind] || (decision ? 'An explicit action is required.' :
      'Choose an action if this can happen.')), host).className = 'muted';
  }

  summary(editor) {
    if (editor.pending) return 'Unapplied JSON';
    const term = editor.model.expression;
    if (term.kind === 'reference') return 'Reference · ' + (term.definitionId || 'Choose a version') +
      (term.version ? ' v' + term.version : '');
    if (term.kind === 'comparison') return term.fieldKey + ' ' + term.op + ' ' +
      term.values.map(v => v === null ? '…' : JSON.stringify(v)).join(', ');
    return term.kind.toUpperCase() + (term.children ? ' · ' + term.children.length + ' conditions' : '');
  }

  validate() {
    const issues = [];
    if (!allows('ReadGroup')) issues.push('Group access is required.');
    if (this.rows.size > 100) issues.push('Use at most 100 steps.');
    if (!$('workflowMinimum').value || !$('workflowMinimum').validity.valid)
      issues.push('Enter a nonnegative whole signature minimum.');
    for (const {node,depth,position} of this.rows.values()) {
      if (position?.editor) position.summary.textContent = this.summary(position.editor);
      if (depth > 8) issues.push(node.id + ' exceeds the maximum depth of 8.');
      if (node.decision && !node.decision.onNoMatch)
        issues.push(node.id + ' needs an explicit On No Match action.');
      if (node.type === 'Approval') validateRequirement(node.requirement, node.id, issues);
      else if (!node.decision && !node.children.length) issues.push(node.id + ' needs a child.');
    }
    try {
      $('workflowPreview').textContent = JSON.stringify(exactJson(this.studio.execution()),null,2);
    } catch (e) {
      $('workflowPreview').textContent = '';
      issues.push(e.message);
    }
    $('workflowFeedback').textContent = issues.join(' ');
    $('savePlan').disabled = !!this.saving || issues.length > 0 || !allows('EditPolicy');
    $('checkWorkflow').disabled = $('previewRoute').disabled = issues.length > 0;
  }

  words(text) {
    return text?.replace(/([a-z])([A-Z])/g, '$1 $2');
  }

  async inspect(preview) {
    const ticket = ++this.sequence;
    const status = $('routeStatus'), results = $('routeResults');
    results.replaceChildren();
    status.dataset.state = 'pending';
    status.textContent = 'Checking routing…';
    try {
      const schema = this.studio.schema;
      const body = {schemaCode:schema.code, schemaVersion:schema.version, flatCriteria:policy().criteria,
        executionDocument:this.studio.execution()};
      const raw = preview ? {context:$('routeContext').value.trim() || '{}'} : {};
      const report = await api('workflows/inspect','POST',body,raw);
      if (ticket !== this.sequence) return;
      const incomplete = report.incompleteReason !== 'None';
      status.dataset.state = report.blocksPublication ? 'error' : incomplete ? 'pending' : 'ok';
      status.textContent = (report.blocksPublication ? 'Publication blocked · you can still save a draft' :
        'Checked by the server') + (incomplete ? ' · Analysis incomplete · ' + report.incompleteReason : '') +
        ' · Effective signature minimum ' + report.effectiveMinimum;
      if (preview) {
        el('h4',['Preview',this.words(report.outcome),this.words(report.feasibility)].filter(Boolean).join(' · '),results);
        for (const n of report.nodes) {
          const line = el('div',null,results);
          line.className = 'route-state';
          const step = button(line,n.id,() => this.rows.get(n.id).heading.click());
          step.setAttribute('aria-label','Select step ' + n.id);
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
        el('summary',[this.words(f.kind),this.words(f.certainty),this.words(f.severity),f.subject,f.related]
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
    }
  }
}
