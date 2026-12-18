// Display stored criteria, including lossless numeric operands from exactJson.
// Use the unit declared by the rule's own schema, never an assumed currency.
function policyCondition(term, schema, compact = false) {
  if (!term) return 'All requests';
  if (term.kind === 'reference') return 'Reference · ' + term.definitionId + ' v' + term.version;
  if (term.child) return 'NOT (' + policyCondition(term.child, schema) + ')';
  if (term.children) {
    const joiner = ' ' + term.kind.toUpperCase() + ' ';
    return '(' + term.children.map(c => policyCondition(c, schema)).join(joiner) + ')';
  }
  const field = schema?.fields?.find(f => f.key === term.fieldKey);
  const label = field?.label || term.fieldKey;
  const euro = field?.kind === 'number' && /\s+EUR$/i.test(label);
  const op = term.op.toUpperCase();
  const values = term.values.map(v => {
    if (typeof v === 'string') return JSON.stringify(v);
    const text = contextText(v);
    return text.replace(/^-?\d+/, digits => digits.replace(/\B(?=(\d{3})+(?!\d))/g, ','));
  });
  const symbol = {EQ:'=', NE:'≠', GT:'>', GTE:'≥', LT:'<', LTE:'≤', IN:'in', NOT_IN:'not in'};
  let comparison = (symbol[op] || op) + ' ' + values.join(', ');
  if (op === 'BETWEEN' || op === 'NOT_BETWEEN') {
    const inverted = op === 'NOT_BETWEEN';
    if (values.length === 1) comparison = (inverted ? '< ' : '≥ ') + values[0];
    else if (compact && euro && term.fieldKey === 'amount' && !inverted) return '€' + values.join(' – €');
    else comparison = (inverted ? 'not between ' : 'between ') + values.join(' and ');
  }
  return euro ? label.replace(/\s+EUR$/i, '') + ' ' + comparison + ' EUR' : label + ' ' + comparison;
}

// Legacy attachments store a flat tree with slash-separated paths into the
// combination rule. Resolve those paths without changing the editable draft.
function storedWorkflow(rows, expression) {
  function build(row) {
    const {id, label, type} = row;
    if (type === 'Approval') {
      const path = (row.expressionPath || '').split('/').filter(Boolean);
      const requirement = row.requirement || path.reduce((node, part) => node?.children?.[part], expression);
      return {id,label,type,requirement};
    }
    const children = rows.filter(r => r.parentId === id).sort((a,b) => a.position - b.position).map(build);
    return {id,label,type,children};
  }
  return build(rows.find(r => r.parentId == null));
}

function renderPolicyDiagram(host, rule, policy, execution, membership) {
  const panel = el('div', null, host);
  panel.className = 'policy-diagram';
  const root = execution?.root || (rule.workflow?.length && storedWorkflow(rule.workflow, policy.expression));
  if (root) {
    const schema = schemas.find(s => s.code === rule.code && s.version === rule.schemaVersion);
    renderReadOnlyWorkflow(root, panel, membership, schema);
  } else signatureDiagram(policy.expression, panel, membership);
}

// Both the version card and the designer review use this read-only tree.
// During review, expose the step elements to attach route results by ID.
function renderReadOnlyWorkflow(root, host, membership, schema, onStep) {
  function node(parent, step, icon, title, caption) {
    const card = el('div', null, parent);
    card.className = 'pd-node';
    card.dataset.kind = step.type;
    if (step.id) {
      card.dataset.id = step.id;
      card.title = workflowHeading(step);
    }
    card.append(studioIcon(icon, 32));
    const text = el('div', null, card);
    el('strong', onStep && step.type === 'Approval' ? 'Approval · ' + title : title, text);
    el('span', caption, text);
    if (step.id && onStep) {
      el('small', step.id, text);
      onStep(step,card);
    }
    return card;
  }

  function approval(step, parent) {
    const req = step.requirement;
    const type = req?.type.replaceAll('_','').toUpperCase();
    if (req?.children?.length || !req) {
      node(parent, step, 'approve', step.label || step.id, 'Approval');
      signatureDiagram(req, parent, membership);
      return;
    }
    const target = req.target;
    const named = step.label && step.label !== target;
    let caption;
    if (type === 'ALLOF') caption = named ? 'All members of ' + target : 'All members required';
    else if (type === 'USER') caption = named ? 'Signature from ' + target : 'Individual signature';
    else caption = req.n + (req.n === 1 ? ' signature' : ' signatures') + (named ? ' from ' + target : ' required');
    const card = node(parent, step, 'approve', step.label || target, caption);
    const members = type !== 'USER' && membership[target];
    if (Array.isArray(members) && members.length) {
      const list = members.join(', ');
      card.title += '\n' + list;
      card.setAttribute('aria-description', list);
      if (onStep) el('small',list,card.lastElementChild);
    }
  }

  function branch(fork, condition, fallback = false) {
    const lane = el('div', null, fork);
    lane.className = 'pd-branch' + (fallback ? ' pd-fallback' : '');
    const edge = el('div', null, lane);
    edge.className = 'pd-edge';
    if (condition) el('span', condition, edge).className = 'pd-condition';
    const target = el('div', null, lane);
    target.className = 'pd-target';
    return target;
  }

  function fallback(parent, action, trigger) {
    const lane = branch(parent, trigger, true);
    if (action.workflow) draw(action.workflow, lane);
    else node(lane, {type:action.kind}, 'arrow', action.kind, action.kind === 'Skip' ? 'No signature' : 'Stop routing');
  }

  function draw(step, parent) {
    if (step.type === 'Approval') return approval(step, parent);
    const route = step.decision;
    const mode = route ? workflowSteps.words(route.mode) :
      {Sequence:'Execute in order', Parallel:'Execute together', Alternative:'Complete any branch'}[step.type];
    const caption = step.label ? step.type + ' · ' + mode : mode;
    node(parent, step, route ? 'decision' : 'workflow', step.label || step.type, caption);
    const children = el('div', null, parent);
    children.className = 'pd-paths';
    const fork = el('div', null, children);
    fork.className = 'pd-fork';
    if (route) {
      for (const item of route.branches) {
        const condition = policyCondition(item.condition.expression, schema, true);
        draw(item.workflow, branch(fork, condition));
      }
      if (route.onNoMatch) fallback(fork, route.onNoMatch, 'No match');
    } else {
      if (step.type === 'Sequence') fork.className = 'pd-sequence';
      for (const child of step.children) draw(child, branch(fork));
      if (step.onAllChildrenSkipped) fallback(children, step.onAllChildrenSkipped, 'If all children skip');
    }
  }

  draw(root, host);
}
