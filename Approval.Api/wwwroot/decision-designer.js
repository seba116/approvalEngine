// Edit the versioned execution document in place. A branch owns both its
// condition editor and its workflow even when moved to a new ordinal position.
class DecisionDesigner {
  constructor(studio) {
    this.studio = studio;
    this.plan = studio.plan;
    this.selected = this.plan.root.id;
    this.editors = new WeakMap();
    this.counter = 0;
    this.help = $('paletteHelp').textContent;
    $('workflowEditor').classList.add('routing');
    $('workflowEnd').textContent = 'Check completion';
    $('workflowMinimum').value = this.plan.minimumDistinctSignatures ?? 1;
    this.invalidate();
  }

  dispose() {
    $('paletteHelp').textContent = this.help;
    $('workflowEditor').classList.remove('routing');
    $('workflowEnd').textContent = 'Approve';
    $('studioProperties').oninput = null;
    for (const id of ['studioPalette','studioProperties','workflowTree','workflowFeedback','workflowPreview','routeResults','planSaved'])
      $(id).replaceChildren();
  }

  change(redraw = true) {
    this.studio.policyRevision++;
    if (redraw) this.render();
    this.invalidate();
  }

  invalidate() {
    workflowSteps.invalidate();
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
    const heading = button(card, workflowHeading(node), () => {
      this.selected = node.id;
      this.render();
      this.focus();
    });
    heading.className = 'workflow-heading';
    workflowHeadingEvents(heading, node.id === this.selected);
    this.rows.set(node.id, {node,replace,depth,position,heading});

    if (node.type === 'Approval') {
      el('div', expressionLabel(node.requirement), card).className = 'muted';
      signatureDiagram(node.requirement, card, groups);
      workflowRouteDrag(this, heading, node, position);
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
    workflowRouteDrag(this, heading, node, position);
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

  properties({node,position,depth,heading,replace}) {
    const host = $('studioProperties');
    host.replaceChildren();
    host.oninput = null;
    workflowProperties(host, node, heading, {
      rename: () => this.change(false),
      allowDecision: this.studio.canDesign && depth < 8,
      changeType: type => {
        if (node.type === 'Approval' || type === 'Decision') return this.wrap(node.id, type);
        if (type === 'Approval') {
          if (node.onAllChildrenSkipped && !confirm('Remove this group and its fallback?')) return this.render();
          delete node.children;
          delete node.onAllChildrenSkipped;
          node.requirement = defaultWorkflowRequirement();
        }
        node.type = type;
        this.change();
        this.focus();
      },
      keepChild: child => {
        replace(child);
        this.selected = child.id;
        this.change();
        this.focus();
      }
    });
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
    } else if (node.type === 'Approval') {
      el('p','Signature requirement',host);
      renderSignatureCombination(node.requirement,host,{
        redraw:() => this.change(), changed:() => this.change(),
        addLabel:'Add requirement',removeLabel:'Remove requirement'
      });
      host.oninput = e => { if (e.target.type === 'number') this.change(false); };
    } else {
      this.fallback(host, node, 'onAllChildrenSkipped', 'On All Children Skipped');
    }
    workflowStepActions(host, node, position, {
      add: () => this.add(node, 'Approval'),
      disableAdd: (route?.branches || node.children)?.length >= 12 || depth >= 8,
      selectAfterEdit: id => {
        this.selected = id;
        this.change();
        this.focus();
      }
    });
    if (node.type !== 'Approval') {
      const group = select(el('label','Wrap selected step',host), ['','Sequence','Parallel','Alternative','Decision'], '', type => {
        if (type) this.wrap(node.id, type);
      });
      group.options[0].textContent = 'Choose a parent…';
      group.options[4].disabled = !this.studio.canDesign;
    }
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
    $('savePlan').disabled = !!workflowSteps.saving || issues.length > 0 || !allows('EditPolicy');
  }

  words(text) {
    return text?.replace(/([a-z])([A-Z])/g, '$1 $2');
  }
}
