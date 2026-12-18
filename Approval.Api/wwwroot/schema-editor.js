let schemaEditing = false;
let originalSchema;

function updateSchemaCancel() {
  const pending = [...$('schemaFields').querySelectorAll('.schema-option-entry input')].some(input => input.value);
  $('cancelSchema').disabled = !pending && $('schema').value === JSON.stringify(originalSchema, null, 2);
}

function schemaAction(parent, label, icon, variant, action) {
  const control = button(parent, label, action);
  control.type = 'button';
  control.className = 'btn btn-' + variant;
  control.prepend(studioIcon(icon, 17));
  return control;
}

function openSchemaEditor(draft, editing, scroll = true) {
  schemaEditing = editing;
  originalSchema = draft;
  $('schema').value = JSON.stringify(draft, null, 2);
  renderSchemaFields(structuredClone(draft));
  if (scroll) $('schemaFields').closest('.schema-authoring').scrollIntoView({block:'start'});
}

function renderSchemaList() {
  const host = $('schemaList');
  host.replaceChildren();
  if (!schemas.length) el('p', 'No schemas registered.', host);
  for (const schema of schemas) {
    const card = el('div', null, host);
    card.className = 'card schema-version';
    const header = el('div', null, card);
    header.className = 'schema-version-heading';
    const title = el('h3', schema.code, header);
    title.append(' · ');
    el('span', 'v' + schema.version, title).className = 'badge schema-badge';
    const actions = el('div', null, header);
    actions.className = 'schema-actions';
    schemaAction(actions, 'Edit', 'edit', 'outline-secondary', () => openSchemaEditor(schema, true));
    schemaAction(actions, 'Edit as new version', 'copy', 'outline-secondary', () => {
      const version = Math.max(...schemas.filter(s => s.code === schema.code).map(s => s.version)) + 1;
      openSchemaEditor({...schema, version}, false);
    });
    for (const f of schema.fields) {
      const row = el('div', null, card);
      row.className = 'schema-field-summary';
      const identity = el('div', null, row);
      el('strong', f.label || f.key, identity);
      if (f.label && f.key !== f.label) el('code', f.key, identity);
      el('span', f.kind, row).className = 'badge schema-kind';
      const properties = el('div', null, row);
      el('span', f.operators.join(', ') || 'No operators', properties);
      if (f.options.length) {
        const options = el('div', null, properties);
        el('span', 'Options', options).className = 'visually-hidden';
        el('span', f.options.join(', '), options).className = 'schema-option-summary';
      }
      const requirements = el('div', null, row);
      requirements.className = 'schema-requirements';
      if (f.requiredInContext) el('span', 'Required in context', requirements);
      if (f.requiredInRule) el('span', 'Required in criteria', requirements);
    }
  }
}

function schemaDropdown(parent, label) {
  const menu = el('details', null, parent);
  menu.className = 'schema-dropdown';
  menu.name = 'schema-field-dropdown';
  const trigger = el('summary', null, menu);
  trigger.className = 'form-select';
  trigger.setAttribute('aria-label', label);
  const selection = el('span', null, trigger);
  selection.className = 'schema-selection';
  const body = el('div', null, menu);
  body.className = 'schema-dropdown-panel';
  menu.addEventListener('keydown', event => {
    if (event.key !== 'Escape' || !menu.open) return;
    event.preventDefault();
    menu.open = false;
    trigger.focus();
  });
  return {menu, selection, body};
}

const schemaOperators = {
  string:['EQ','IN','GT','GTE','LT','LTE'],
  number:['EQ','GT','GTE','LT','LTE','BETWEEN','IN'],
  boolean:['EQ','IN']
};
const defaultSchemaOperators = {
  string:['EQ','IN'],
  number:schemaOperators.number,
  boolean:['EQ']
};

function renderSchemaOperators(parent, field, sync) {
  const control = el('div', null, parent);
  control.className = 'schema-property';
  el('span', 'Operators', control);
  const {selection, body} = schemaDropdown(control, 'Operators');
  const controls = [];
  function update() {
    selection.replaceChildren();
    for (const op of field.operators) el('span', op, selection).className = 'badge schema-badge';
    if (!field.operators.length) el('span', 'Select operators', selection).className = 'schema-placeholder';
    for (const [op, option] of controls) option.setAttribute('aria-pressed', String(field.operators.includes(op)));
  }
  for (const op of new Set([...schemaOperators[field.kind], ...field.operators])) {
    const option = schemaAction(body, op, 'check', 'light', () => {
      if (field.operators.includes(op)) field.operators = field.operators.filter(value => value !== op);
      else field.operators.push(op);
      sync();
      update();
    });
    controls.push([op, option]);
  }
  update();
}

function renderSchemaOptions(parent, field, sync, pendingChanged) {
  const control = el('div', null, parent);
  control.className = 'schema-property';
  el('span', 'Allowed values', control);
  const {menu, selection, body} = schemaDropdown(control, 'Allowed values');
  const list = el('div', null, body);
  list.className = 'schema-option-list';
  const entry = el('form', null, body);
  entry.className = 'schema-option-entry';
  const value = input(entry, '', pendingChanged);
  value.className = 'form-control';
  value.placeholder = 'Type a value';
  value.setAttribute('aria-label','New allowed value');
  const add = el('button', null, entry);
  add.type = 'submit';
  add.className = 'btn btn-outline-primary';
  add.title = 'Add option';
  add.setAttribute('aria-label', 'Add option');
  add.append(studioIcon('plus',17));
  const help = el('div', 'Press Enter to add each value.', body);
  help.className = 'schema-option-help';

  function update() {
    selection.replaceChildren();
    list.replaceChildren();
    if (!field.options.length) el('span', 'Any value', selection).className = 'schema-placeholder';
    for (const [index, option] of field.options.entries()) {
      el('span', option, selection).className = 'badge schema-badge';
      const item = el('span', option, list);
      item.className = 'schema-option';
      schemaAction(item, 'Remove option ' + option, 'close', 'light', () => {
        field.options.splice(index, 1);
        sync();
        update();
        value.focus();
      }).classList.add('schema-icon-button');
    }
  }

  entry.onsubmit = event => {
    event.preventDefault();
    const text = value.value.trim();
    if (!text) return;
    if (!field.options.includes(text)) {
      field.options.push(text);
      sync();
      update();
    }
    value.value = '';
    pendingChanged();
    if (menu.open) value.focus();
  };
  menu.addEventListener('toggle', () => {
    if (menu.open) value.focus();
  });
  update();
}

function renderSchemaFields(draft) {
  const host = $('schemaFields');
  host.replaceChildren();
  const sync = () => {
    $('schema').value = JSON.stringify(draft, null, 2);
    updateSchemaCancel();
  };
  const makeInput = (parent, label, value, change, type = 'text') => {
    const wrapper = el('label', label, parent);
    wrapper.className = 'schema-property';
    const control = input(wrapper, value, next => { change(next); sync(); }, type);
    control.className = 'form-control';
    return control;
  };
  const identity = el('div', null, host);
  identity.className = 'schema-identity';
  makeInput(identity, 'Schema code', draft.code, value => draft.code = value).disabled = schemaEditing;
  const version = makeInput(identity, 'Version', draft.version, value => draft.version = Number(value), 'number');
  version.min = '1';
  version.disabled = schemaEditing;
  $('saveSchema').replaceChildren(studioIcon('save',18), schemaEditing ? 'Save changes' : 'Save schema');

  const cards = el('div', null, host);
  cards.className = 'schema-field-cards';
  // Keep the original with its card even when a key changes or a sibling is removed.
  function drawField(card, field, original) {
    card.replaceChildren();
    field.operators ??= [];
    field.options ??= [];
    card.className = 'card schema-field-card';
    const heading = el('div', null, card);
    heading.className = 'schema-field-heading';
    const title = el('h4', field.label || field.key || 'New field', heading);
    const actions = el('div', null, heading);
    actions.className = 'schema-actions';
    function removeField() {
      const next = card.nextElementSibling || card.previousElementSibling;
      draft.fields.splice(draft.fields.indexOf(field), 1);
      card.remove();
      sync();
      (next?.querySelector('input') || $('addSchemaField')).focus();
    }
    const cancel = schemaAction(actions, 'Cancel changes', 'undo', 'outline-secondary', () => {
      if (!original) return removeField();
      const restored = structuredClone(original);
      draft.fields[draft.fields.indexOf(field)] = restored;
      drawField(card, restored, original);
      sync();
      card.querySelector('input').focus({preventScroll:true});
    });
    cancel.title = original ? 'Restore this field' : 'Discard this new field';
    const remove = schemaAction(actions, 'Remove field', 'trash', 'outline-danger', removeField);
    remove.title = 'Remove field';
    remove.classList.add('schema-icon-button');

    function updateCancel() {
      const pending = card.querySelector('.schema-option-entry input')?.value;
      cancel.disabled = !pending && JSON.stringify(field) === JSON.stringify(original);
    }
    function syncField() {
      sync();
      updateCancel();
    }
    const properties = el('div', null, card);
    properties.className = 'schema-field-properties';
    makeInput(properties, 'Field key', field.key, value => {
      field.key = value;
      title.textContent = field.label || value || 'New field';
      updateCancel();
    });
    makeInput(properties, 'Label', field.label, value => {
      field.label = value;
      title.textContent = value || field.key || 'New field';
      updateCancel();
    });
    const kind = el('label', 'Type', properties);
    kind.className = 'schema-property';
    select(kind, Object.keys(schemaOperators), field.kind, value => {
      field.kind = value;
      field.operators = [...defaultSchemaOperators[value]];
      field.options = [];
      sync();
      drawField(card, field, original);
      card.querySelector('select').focus();
    }).className = 'form-select';

    const rules = el('div', null, card);
    rules.className = 'schema-field-rules';
    renderSchemaOperators(rules, field, syncField);
    renderSchemaOptions(rules, field, syncField, () => {
      updateCancel();
      updateSchemaCancel();
    });
    const flags = el('div', null, card);
    flags.className = 'schema-flags';
    for (const [key,label] of [['requiredInContext','Required in context'], ['requiredInRule','Required in criteria']]) {
      const checkbox = el('label', null, flags);
      const control = el('input', null, checkbox);
      control.type = 'checkbox';
      control.className = 'form-check-input';
      control.checked = !!field[key];
      checkbox.append(label);
      control.onchange = () => { field[key] = control.checked; syncField(); };
    }
    updateCancel();
  }

  const originals = new Map(originalSchema.fields.map(field => [field.key, field]));
  for (const field of draft.fields) {
    drawField(el('div', null, cards), field, originals.get(field.key));
  }

  schemaAction(host, 'Add field', 'plus', 'outline-primary', () => {
    const field = {key:'', label:'', kind:'string', operators:[...defaultSchemaOperators.string],
      options:[], requiredInContext:false, requiredInRule:false};
    draft.fields.push(field);
    const card = el('div', null, cards);
    drawField(card, field);
    sync();
    card.querySelector('input').focus();
  }).id = 'addSchemaField';
  updateSchemaCancel();
}

function setupSchemaEditor() {
  const source = $('schema');
  $('cancelSchema').prepend(studioIcon('undo', 17));
  $('cancelSchema').onclick = () => {
    openSchemaEditor(originalSchema, schemaEditing);
    $('schemaFields').querySelector('input:enabled, #addSchemaField').focus({preventScroll:true});
  };
  const newSchema = $('newSchema');
  newSchema.prepend(studioIcon('plus',18));
  newSchema.onclick = () => {
    openSchemaEditor({code:'', version:1, fields:[]}, false);
    $('schemaFields').querySelector('input').focus();
  };
  source.oninput = () => {
    updateSchemaCancel();
    let draft;
    try { draft = JSON.parse(source.value); }
    catch { return; }
    if (Array.isArray(draft?.fields) && draft.fields.every(field => field && Object.hasOwn(schemaOperators, field.kind)))
      renderSchemaFields(draft);
  };
  $('schemaWorkspace').addEventListener('focusout', event => {
    const menu = event.target.closest('.schema-dropdown[open]');
    if (menu && event.relatedTarget && !menu.contains(event.relatedTarget)) menu.open = false;
  });
  document.addEventListener('click', event => {
    const menu = $('schemaFields').querySelector('.schema-dropdown[open]');
    if (menu && !event.composedPath().includes(menu)) menu.open = false;
  });
  $('saveSchema').onclick = () => run(async () => {
    // Include a value left in the entry field when the user clicks Save.
    for (const form of $('schemaFields').querySelectorAll('form.schema-option-entry')) form.requestSubmit();
    const submitted = JSON.parse(source.value);
    const workspace = $('schemaWorkspace');
    workspace.inert = true;
    try {
      await api('schemas', schemaEditing ? 'PUT' : 'POST', submitted);
      openSchemaEditor(submitted, schemaEditing, false);
    } finally {
      workspace.inert = false;
    }
    await refresh();
  });
  openSchemaEditor({code:'NEW_USE_CASE', version:1, fields:[{
    key:'category', label:'Category', kind:'string', operators:['EQ','IN'], options:['A','B'],
    requiredInContext:true, requiredInRule:false
  }]}, false, false);
}
