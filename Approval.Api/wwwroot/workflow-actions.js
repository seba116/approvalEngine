// Both workflow editors share the same inspector and keyboard commands.
// Labels are presentation only. Selection, routing and edits always use the ID.
function workflowHeading(node) {
  return node.type + ' · ' + (node.label || node.id);
}

function workflowProperties(host, node, heading, {rename, changeType, keepChild, allowDecision}) {
  const title = el('label', 'Step label', host);
  title.className = 'step-label';
  const label = input(title, node.label, value => {
    if (value.trim()) node.label = value.trim();
    else delete node.label;
    heading.textContent = workflowHeading(node);
    rename();
  });
  label.maxLength = 80;
  label.placeholder = node.id;
  el('small', 'ID · ' + node.id, host).className = 'step-id';

  const fieldset = el('fieldset', null, host);
  fieldset.className = 'step-types';
  el('legend', 'Node type', fieldset);
  const choices = el('div', null, fieldset);
  const children = node.decision?.branches || node.children || [];
  const types = node.decision ? ['Decision'] : ['Approval', 'Sequence', 'Parallel', 'Alternative'];
  if (!node.decision && allowDecision) types.push('Decision');
  for (const type of types) {
    const option = el('label', null, choices);
    const radio = el('input', null, option);
    radio.type = 'radio';
    radio.name = 'step-type';
    radio.value = type;
    radio.checked = node.type === type;
    radio.disabled = type === 'Approval' && children.length > 0;
    radio.onchange = () => { if (radio.checked) changeType(type); };
    option.append(type);
  }
  const help = node.decision ? 'Conditions belong to this Decision. Wrap it in a group to keep its routing.' :
    node.type === 'Approval' ? 'Choosing a group places this approval inside it and keeps its signature rule.' :
    children.length ? 'An Approval cannot contain other steps.' :
    'This group is empty. Add a step or switch to Approval.';
  const hint = el('p', help, fieldset);
  if (!node.decision && allowDecision) hint.append(' Decision wraps this step in a conditional branch.');
  hint.id = 'step-type-hint';
  fieldset.setAttribute('aria-describedby', hint.id);
  if (children.length === 1) {
    const child = node.decision ? children[0].workflow : children[0];
    hint.append(' Keep only child replaces this ' + node.type + ' with ' + workflowHeading(child) + '.');
    workflowAction(fieldset, 'keep', 'Keep only child', () => {
      const lost = node.decision ? ', its condition and fallback' : node.onAllChildrenSkipped ? ' and its fallback' : '';
      if (confirm('Remove ' + workflowHeading(node) + lost + '? Keep ' + workflowHeading(child) + '.')) keepChild(child);
    });
  } else if (children.length > 1 && !node.decision) {
    hint.append(' Move or remove steps until one child remains to keep it without the group.');
  }
}

const workflowIcons = {
  add: 'M12 5v14M5 12h14',
  up: 'M12 20V4m-7 7 7-7 7 7',
  down: 'M12 4v16m-7-7 7 7 7-7',
  remove: 'M4 6h16M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7',
  keep: 'M19 11V5H5v14h6m2-6h8v8h-8z',
  rename: 'M4 16 16 4l4 4L8 20H4zM13 7l4 4'
};

function workflowAction(host, action, text, run, disabled = false) {
  const control = button(host, text, () => { if (!workflowReadOnly()) run(); });
  control.dataset.stepAction = action;
  control.disabled = disabled;
  const icon = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  icon.setAttribute('viewBox', '0 0 24 24');
  icon.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS(icon.namespaceURI, 'path');
  path.setAttribute('d', workflowIcons[action]);
  icon.append(path);
  control.prepend(icon);
  const shortcut = {up:'↑', down:'↓', remove:'Del'}[action];
  if (shortcut) el('kbd', shortcut, control).setAttribute('aria-hidden', 'true');
  return control;
}

function workflowStepActions(host, node, position, {add, disableAdd, selectAfterEdit}) {
  const canAdd = node.type !== 'Approval';
  if (!position && !canAdd) return;
  const actions = el('div', null, host);
  actions.className = 'step-order';
  if (canAdd) workflowAction(actions, 'add', node.decision ? 'Add branch' : 'Add approval step', add, disableAdd);
  if (!position) return;

  const {parent,items,index} = position;
  const label = parent.decision ? 'branch' : 'step';
  const item = items[index];
  actions.prepend(el('p', parent.type + ' · ' + label + ' ' + (index + 1) + ' of ' + items.length));
  function move(delta) {
    const target = index + delta;
    [items[index],items[target]] = [items[target],item];
    selectAfterEdit(node.id);
  }
  workflowAction(actions, 'up', 'Move up', () => move(-1), index === 0);
  workflowAction(actions, 'down', 'Move down', () => move(1), index === items.length - 1);
  workflowAction(actions, 'remove', 'Remove ' + label, () => {
    const warning = node.type === 'Approval' ? '' : ' and all its children';
    if (!confirm('Remove ' + workflowHeading(node) + warning + '?')) return;
    items.splice(index, 1);
    selectAfterEdit(parent.id);
  }, items.length === 1);
  if (items.length === 1)
    el('p', 'This is the only ' + label + '. Add another before removing it, or select the parent and choose Keep only child.', actions);
}

// Select before invoking a command. Rendering may replace the original
// heading, so use the new inspector's buttons (including their disabled state).
function workflowHeadingEvents(heading, selected) {
  heading.setAttribute('aria-pressed', String(selected));
  heading.setAttribute('aria-haspopup', 'menu');
  heading.setAttribute('aria-keyshortcuts', 'ArrowUp ArrowDown Delete Shift+F10');
  const selectStep = () => { if (!selected) heading.click(); };
  heading.onkeydown = event => {
    if (event.altKey || event.metaKey || event.ctrlKey || workflowReadOnly()) return;
    const command = {ArrowUp:'up', ArrowDown:'down', Delete:'remove'}[event.key];
    if (event.shiftKey && event.key === 'F10' || event.key === 'ContextMenu') {
      event.preventDefault();
      const bounds = heading.getBoundingClientRect();
      selectStep();
      workflowNodeMenu(bounds.left, bounds.bottom);
    } else if (!event.shiftKey && command) {
      event.preventDefault();
      if (event.key === 'Delete' && event.repeat) return;
      selectStep();
      $('studioProperties').querySelector('[data-step-action="' + command + '"]')?.click();
    }
  };
  heading.parentElement.oncontextmenu = event => {
    event.stopPropagation();
    if (workflowReadOnly() || event.target.closest('input, textarea, select')) return;
    event.preventDefault();
    selectStep();
    workflowNodeMenu(event.clientX, event.clientY);
  };
}

function workflowNodeMenu(x, y) {
  const props = $('studioProperties');
  const menu = el('div', null, document.body);
  menu.className = 'workflow-menu';
  menu.setAttribute('role', 'menu');
  menu.setAttribute('aria-label', 'Step actions');
  menu.popover = 'manual';
  const dismiss = new AbortController();
  const close = (restore = true) => {
    dismiss.abort();
    menu.remove();
    if (restore) $('workflowTree').querySelector('[aria-pressed="true"]')?.focus({preventScroll:true});
  };
  workflowAction(menu, 'rename', 'Rename step', () => {
    close();
    props.querySelector('.step-label input').select();
  });
  for (const source of props.querySelectorAll('[data-step-action]')) {
    const item = source.cloneNode(true);
    item.onclick = () => { close(); if (source.isConnected) source.click(); };
    menu.append(item);
  }
  for (const item of menu.children) {
    item.setAttribute('role', 'menuitem');
    item.tabIndex = -1;
  }
  menu.onkeydown = event => {
    if (event.key === 'Escape' || event.key === 'Tab') {
      event.preventDefault();
      close();
      return;
    }
    const items = [...menu.querySelectorAll('button:enabled')];
    const delta = {ArrowUp:-1, ArrowDown:1}[event.key];
    if (delta) {
      event.preventDefault();
      items[(items.indexOf(document.activeElement) + items.length + delta) % items.length].focus();
    }
  };
  // Right-click opens on pointer down in some browsers. Native light
  // dismissal on the matching pointer up would immediately close the menu.
  for (const event of ['pointerdown', 'focusin']) {
    document.addEventListener(event, e => {
      if (!menu.contains(e.target)) close(false);
    }, {capture:true, signal:dismiss.signal});
  }
  window.addEventListener('blur', () => close(false), {signal:dismiss.signal});
  menu.showPopover();
  menu.style.left = Math.max(4, Math.min(x, innerWidth - menu.offsetWidth - 8)) + 'px';
  menu.style.top = Math.max(4, Math.min(y, innerHeight - menu.offsetHeight - 8)) + 'px';
  menu.firstChild.focus();
}

// A Decision branch moves as one item with its condition. Ordinary steps
// can also move to another group, but never inside their own subtree.
function workflowRouteDrag(designer, heading, node, position) {
  const format = 'application/x-approval-step';
  function target(element, parent, items, before) {
    element.ondragover = event => {
      if (workflowReadOnly() || !event.dataTransfer.types.includes(format)) return;
      event.preventDefault();
      event.stopPropagation();
      element.classList.add('drop-active');
    };
    element.ondragleave = () => element.classList.remove('drop-active');
    element.ondrop = event => {
      event.preventDefault();
      event.stopPropagation();
      element.classList.remove('drop-active');
      if (workflowReadOnly()) return;
      const source = designer.rows.get(event.dataTransfer.getData(format));
      const from = source?.position;
      if (!from || source.heading.parentElement.contains(element)) return;
      if (from.parent !== parent && (from.parent.decision || parent.decision || items.length >= 12)) return;
      const [item] = from.items.splice(from.index, 1);
      items.splice(before ? items.indexOf(before) : items.length, 0, item);
      designer.selected = source.node.id;
      designer.change();
      designer.focus();
    };
  }
  if (position) {
    heading.draggable = true;
    heading.ondragstart = event => {
      if (workflowReadOnly()) return event.preventDefault();
      event.dataTransfer.setData(format, node.id);
      event.dataTransfer.effectAllowed = 'move';
    };
    target(heading, position.parent, position.items, position.items[position.index]);
  }
  if (node.children || node.decision) {
    const zone = el('div', node.decision ? 'Move branch to end' : 'Drop step here · ' + node.type, heading.parentElement);
    zone.className = 'workflow-dropzone';
    zone.dataset.parent = node.id;
    target(zone, node, node.children || node.decision.branches);
  }
}
