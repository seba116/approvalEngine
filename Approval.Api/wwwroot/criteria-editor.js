// The server owns validation, evaluation and witness generation. Keep operand
// tokens exact across both views, including decimals beyond JS Number precision.
function exactJson(text) {
  return JSON.parse(text, (key, value, context) => {
    if (typeof value !== 'number') return value;
    if (!context?.source) throw Error('This editor needs a browser with lossless JSON support.');
    if (JSON.stringify(value) === context.source) return value;
    return JSON.rawJSON(context.source);
  });
}

function criterionLeaf(schema, grants) {
  const fieldKey = schema.fields.find(f => Object.hasOwn(grants, f.key)).key;
  return {kind:'comparison', fieldKey, op:grants[fieldKey][0], values:[null]};
}

function criterionDocument(expression) {
  return expression ? {semanticsVersion:2, mode:'conditional', expression}
    : {semanticsVersion:2, mode:'unconditional'};
}

function referenceChoice(parent, label, revisions, value, change) {
  const box = el('label', label, parent);
  const picker = el('select', null, box);
  el('option', 'Select a published version', picker).value = '';
  for (const r of revisions) {
    const key = r.definitionId + '/' + r.version;
    el('option', r.name + ' · v' + r.version + ' · schema v' + r.schemaVersion + ' · ' + r.definitionId, picker).value = key;
  }
  if (value && ![...picker.options].some(o => o.value === value))
    el('option', 'Unavailable · ' + value, picker).value = value;
  picker.value = value || '';
  picker.onchange = () => {
    const [definitionId, version] = picker.value.split('/');
    change(definitionId ? {kind:'reference', definitionId, version:Number(version)} : null);
  };
  return picker;
}

class CriteriaEditor {
  constructor(host, {schema, grants, revisions, usage, title, document, changed}) {
    Object.assign(this, {host, schema, grants, revisions, usage, changed, model:document});
    this.sequence = 0;
    this.leaf = () => criterionLeaf(schema, grants);
    host.className = 'boolean-editor';
    host.setAttribute('role', 'group');
    host.setAttribute('aria-label', title);
    const head = el('div', null, host);
    head.className = 'criteria-bar';
    el('strong', title, head);
    const views = el('div', null, head);
    this.visual = button(views, 'Graphical', () => this.view(false));
    this.structured = button(views, 'Structured', () => this.view(true));
    this.tree = el('div', null, host);
    this.source = el('div', null, host);
    this.text = el('textarea', null, el('label', 'Criteria JSON', this.source));
    this.text.spellcheck = false;
    this.text.oninput = () => {
      this.pending = true;
      this.touch(false);
      this.status.textContent = 'Apply your JSON changes before saving.';
    };
    button(this.source, 'Apply JSON', () => this.apply());
    button(this.source, 'Discard JSON changes', () => {
      if (!this.pending || confirm('Discard unapplied JSON changes?')) {
        this.pending = false;
        this.changed();
        this.invalidate();
        this.view(false);
      }
    });
    const check = el('div', null, host);
    check.className = 'criteria-check';
    button(check, 'Validate criteria', () => this.check());
    const options = el('details', null, check);
    el('summary', 'Compare and test', options);
    if (revisions.length) {
      el('p', usage === 'entry' ? 'Compare as equal-priority entries.' :
        'Compare in First Match order, with this condition first and Skip on no match.', options);
      referenceChoice(options, 'Compare with', revisions, '', pin => {
        this.comparison = pin && criterionDocument(pin);
        this.invalidate();
      });
    }
    if (allows('Simulate')) {
      this.context = el('textarea', null, el('label', 'Test context (optional JSON object)', options));
      this.context.placeholder = '{}';
      this.context.oninput = () => this.invalidate();
      button(options, 'Run test', () => this.check(true));
    } else if (!revisions.length) options.hidden = true;
    this.status = el('div', null, host);
    this.status.className = 'criteria-notice';
    this.status.setAttribute('role', 'status');
    this.results = el('div', null, host);
    this.view(false);
    this.invalidate();
  }

  invalidate() {
    clearTimeout(this.timer);
    this.sequence++;
    this.results.replaceChildren();
    this.status.dataset.state = 'pending';
    this.status.textContent = 'Not checked · validate the current expression.';
  }

  touch(background = true) {
    this.changed();
    this.invalidate();
    if (background) this.timer = setTimeout(() => this.check(), 750);
  }

  value() {
    if (this.pending) throw Error('Apply or discard your JSON changes first.');
    return this.model;
  }

  view(structured) {
    if (!structured && this.pending) {
      this.status.textContent = 'Apply or discard your JSON changes first.';
      this.text.focus();
      return;
    }
    this.tree.hidden = structured;
    this.source.hidden = !structured;
    this.visual.setAttribute('aria-pressed', String(!structured));
    this.structured.setAttribute('aria-pressed', String(structured));
    if (structured) {
      if (!this.pending) this.text.value = JSON.stringify(this.model, null, 2);
    } else this.draw();
  }

  request() {
    return {schemaCode:this.schema.code, schemaVersion:this.schema.version, usage:this.usage};
  }

  async apply() {
    this.invalidate();
    const ticket = this.sequence;
    try {
      const raw = this.text.value;
      const model = exactJson(raw);
      // Submit the original object text so duplicate properties cannot disappear on parse.
      await api('criteria/resolve', 'POST', this.request(), {document:raw});
      if (ticket !== this.sequence || !this.host.isConnected) return;
      this.model = model;
      this.pending = false;
      this.touch();
      this.view(false);
      this.visual.focus();
    } catch (error) { this.error(ticket, error); }
  }

  error(ticket, error) {
    if (ticket !== this.sequence || !this.host.isConnected) return;
    this.status.dataset.state = 'error';
    this.status.textContent = 'Validation error · ' + error.message;
  }

  async check(test = false) {
    if (!this.host.isConnected) return;
    this.invalidate();
    const ticket = this.sequence;
    this.status.textContent = 'Checking with the server…';
    try {
      const body = {...this.request(), document:this.value(), compareWith:this.comparison || undefined};
      const raw = test ? {context:this.context.value.trim() || '{}'} : {};
      const report = await api('criteria/analyze', 'POST', body, raw);
      if (ticket !== this.sequence || !this.host.isConnected) return;
      const incomplete = report.incompleteReason !== 'None';
      this.status.dataset.state = report.blocksPublication ? 'error' : incomplete ? 'pending' : 'ok';
      this.status.textContent = (report.blocksPublication ? 'Publication blocker' :
        incomplete ? 'Analysis incomplete' : 'Checked by the server') + (incomplete ? ' · ' + report.incompleteReason : '');
      const outcome = report.trace.at(-1)?.result;
      if (outcome) {
        this.status.textContent += ' · ' + (outcome === 'Unknown' ? 'Unknown · execution would stop' : outcome);
        if (outcome === 'Unknown') this.status.dataset.state = 'error';
        for (const node of report.trace) el('div', node.path + ' → ' + node.result, this.results);
      }
      for (const pin of report.references)
        el('p', pin.path + ' · ' + pin.name + ' v' + pin.version + ' · ' + pin.definitionId, this.results);
      for (const f of report.findings) {
        const row = el('details', null, this.results);
        row.open = f.certainty !== 'NoIssueDetected';
        const words = s => s.replace(/([a-z])([A-Z])/g, '$1 $2');
        el('summary', [words(f.kind), words(f.certainty), words(f.severity), f.subject, f.related].filter(Boolean).join(' · '), row);
        if (f.reason && f.reason !== 'None') el('p', f.reason, row);
        if (f.witness) {
          el('pre', 'Verified example · ' + JSON.stringify(f.witness), row);
          if (this.context) button(row, 'Test this example', () => {
            this.context.value = JSON.stringify(f.witness);
            this.context.closest('details').open = true;
            this.check(true);
          });
        }
      }
    } catch (error) { this.error(ticket, error); }
  }

  draw(focusPath) {
    this.tree.replaceChildren();
    const redraw = path => { this.touch(); this.draw(path); };
    if (this.usage === 'entry') {
      const mode = select(el('label', 'Entry mode', this.tree), ['conditional','unconditional'], this.model.mode, mode => {
        if (mode === 'unconditional' && !confirm('Replace the Entry condition with an unconditional match?')) {
          this.draw();
          return;
        }
        this.model = criterionDocument(mode === 'conditional' ? this.leaf() : null);
        redraw('1');
      });
      if (!this.model.expression) {
        el('p', 'Match all contexts. Required criteria still apply.', this.tree);
        if (focusPath) mode.focus();
        return;
      }
    }
    let focus;
    const drawNode = (parent, node, replace, path, siblings, index) => {
      const card = el('div', null, parent);
      card.className = 'criteria-node';
      card.dataset.kind = node.kind;
      card.setAttribute('role', 'group');
      card.setAttribute('aria-label', 'Condition ' + path);
      const bar = el('div', null, card);
      bar.className = 'criteria-bar';
      const kind = select(bar, ['comparison','reference','and','or','not'], node.kind, next => {
        const group = next === 'and' || next === 'or';
        let value;
        if (group) value = {kind:next, children:node.children || [node]};
        else if (next === 'not') value = {kind:next, child:node};
        else {
          if ((node.children || node.child) && !confirm('Replace the entire group?')) return this.draw(path);
          value = next === 'comparison' ? this.leaf() : {kind:'reference',definitionId:'',version:0};
        }
        replace(value);
        redraw(path);
      });
      kind.setAttribute('aria-label', 'Condition type ' + path);
      const labels = ['Comparison','Reference','AND · all','OR · any','NOT · invert'];
      [...kind.options].forEach((o,i) => o.textContent = labels[i]);
      if (authenticatedSession.mode === 'Demo') kind.querySelector('option[value="reference"]').remove();
      if (path === focusPath) focus = kind;
      const actions = el('div', null, bar);
      if (node.child || node.children?.length === 1)
        button(actions, 'Ungroup', () => { replace(node.child || node.children[0]); redraw(path); });
      if (siblings) {
        const base = path.slice(0, path.lastIndexOf('.'));
        const move = delta => {
          const target = index + delta;
          [siblings[target],siblings[index]] = [siblings[index],siblings[target]];
          redraw(base + '.' + (target+1));
        };
        button(actions, 'Move up', () => move(-1)).disabled = index === 0;
        button(actions, 'Move down', () => move(1)).disabled = index === siblings.length-1;
        button(actions, 'Remove condition', () => {
          siblings.splice(index, 1);
          redraw(base);
        }).disabled = siblings.length === 1;
      }
      if (node.children) {
        node.children.forEach((child,i) => drawNode(card, child, v => node.children[i] = v, path + '.' + (i+1), node.children, i));
        button(card, 'Add condition', () => {
          node.children.push(this.leaf());
          redraw(path + '.' + node.children.length);
        });
      } else if (node.child) drawNode(card, node.child, v => node.child = v, path + '.1');
      else if (node.kind === 'reference') {
        referenceChoice(card, 'Published definition', this.revisions, node.definitionId && node.definitionId + '/' + node.version,
          value => { replace(value || {kind:'reference',definitionId:'',version:0}); redraw(path); });
      } else this.drawComparison(card, node, () => redraw(path));
    };
    drawNode(this.tree, this.model.expression, value => this.model.expression = value, '1');
    focus?.focus();
  }

  drawComparison(card, node, redraw) {
    const row = el('div', null, card);
    row.className = 'criteria-operands';
    const fields = this.schema.fields.filter(f => Object.hasOwn(this.grants, f.key));
    const field = fields.find(f => f.key === node.fieldKey);
    const picker = select(el('label', 'Field', row), fields.map(f => f.key), node.fieldKey, key => {
      Object.assign(node, {fieldKey:key, op:this.grants[key][0], values:[null]});
      redraw();
    });
    [...picker.options].forEach((o,i) => o.textContent = (fields[i].label || fields[i].key) +
      (fields[i].requiredInRule ? ' · required in Entry' : ''));
    if (!field) {
      el('p', 'Field unavailable · ' + node.fieldKey, row);
      return;
    }
    select(el('label', 'Operator', row), this.grants[node.fieldKey], node.op, op => {
      node.op = op;
      node.values = [node.values[0] ?? null];
      if (['BETWEEN','NOT_BETWEEN'].includes(op) && field.kind !== 'number') node.values.push(null);
      redraw();
    });
    const range = ['BETWEEN','NOT_BETWEEN'].includes(node.op);
    const parseNumber = text => /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(text) ? JSON.rawJSON(text) : null;
    if (range && field.kind === 'number') {
      renderNumericRange(row, node, parseNumber, () => this.touch());
      return;
    }
    const list = ['IN','NOT_IN'].includes(node.op);
    node.values.forEach((value,i) => {
      const label = el('label', range ? (i ? 'Upper bound' : 'Lower bound') : 'Value ' + (i+1), row);
      const display = value === null ? '' : typeof value === 'string' ? value : JSON.stringify(value);
      const options = field.options?.length ? field.options : field.kind === 'boolean' ? ['true','false'] : [];
      const set = text => {
        if (field.kind === 'number') {
          // A partial edit must invalidate the last good value, never silently save it.
          node.values[i] = parseNumber(text);
        } else node.values[i] = field.kind === 'boolean' ? text === 'true' : text;
        this.touch();
      };
      if (options.length) {
        const choice = select(label, options, display, set);
        const placeholder = new Option('Choose…', '');
        placeholder.disabled = true;
        choice.prepend(placeholder);
        if (value === null) choice.selectedIndex = 0;
      } else {
        const control = input(label, display, set);
        if (field.kind === 'number') control.inputMode = 'decimal';
      }
      if (list && node.values.length > 1)
        button(row, 'Remove value ' + (i+1), () => { node.values.splice(i,1); redraw(); });
    });
    if (list || (range && node.values.length === 1))
      button(row, range ? 'Add upper bound' : 'Add value', () => { node.values.push(null); redraw(); });
  }
}
