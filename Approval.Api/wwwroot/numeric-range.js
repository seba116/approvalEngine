// The policy format represents an unlimited upper bound by omitting the
// second operand. A finite bound with an empty input remains invalid.
function renderNumericRange(host, comparison, parse, changed) {
  const range = el('div', null, host);
  range.className = 'numeric-range';
  const display = value => value == null ? '' : JSON.stringify(value);
  const lower = input(el('label', 'Lower bound', range), display(comparison.values[0]), text => {
    comparison.values[0] = parse(text);
    changed();
  });
  const upper = input(el('label', 'Upper bound', range), '', text => {
    finiteText = text;
    comparison.values[1] = parse(text);
    changed();
  });
  for (const control of [lower, upper]) control.inputMode = 'decimal';

  let unlimited = comparison.values.length === 1;
  let finiteText = display(comparison.values[1]);
  const toggle = button(range, '∞', () => {
    unlimited = !unlimited;
    if (unlimited) comparison.values.length = 1;
    else comparison.values[1] = parse(finiteText);
    update();
    changed();
  });
  toggle.className = 'btn btn-outline-primary range-unlimited';
  toggle.setAttribute('aria-label', 'Unlimited upper bound');
  toggle.title = 'Unlimited upper bound';
  function update() {
    upper.disabled = unlimited;
    upper.value = unlimited ? '∞' : finiteText;
    toggle.setAttribute('aria-pressed', String(unlimited));
  }
  update();
}
