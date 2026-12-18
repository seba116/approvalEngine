// Only choosing an option or removing a chip changes the signer selection.
// Typing filters names and never submits a free-form identity.
class SignerPicker {
  static nextId = 0;

  constructor(host, {multiple = false, label, onChange}) {
    this.multiple = multiple;
    this.onChange = onChange;
    this.options = [];
    this.selected = new Set();
    const id = host.id || 'signer-picker-' + (++SignerPicker.nextId);
    host.classList.add('signer-picker');
    host.replaceChildren();

    const field = el('div', null, host);
    field.className = 'form-control signer-field';
    field.append(studioIcon('search', 18));
    this.chips = el('div', null, field);
    this.chips.className = 'signer-chips';
    const search = this.search = el('input', null, field);
    search.id = id + '-input';
    search.placeholder = 'Search by name';
    search.autocomplete = 'off';
    search.spellcheck = false;
    search.setAttribute('role', 'combobox');
    search.setAttribute('aria-label', label);
    search.setAttribute('aria-autocomplete', 'list');
    search.setAttribute('aria-expanded', 'false');

    const toggle = this.toggle = el('button', null, field);
    toggle.type = 'button';
    toggle.tabIndex = -1;
    toggle.setAttribute('aria-label', 'Toggle ' + label);
    toggle.append(studioIcon('down', 18));
    const list = this.list = el('div', null, host);
    list.id = id + '-options';
    list.tabIndex = -1;
    list.hidden = true;
    list.className = 'dropdown-menu signer-options';
    list.setAttribute('role', 'listbox');
    list.setAttribute('aria-label', label);
    if (multiple) list.setAttribute('aria-multiselectable', 'true');
    search.setAttribute('aria-controls', list.id);

    search.onfocus = () => search.select();
    search.onblur = () => this.close();
    search.oninput = () => this.show(search.value);
    search.onkeydown = event => this.handleKey(event);
    // Keep keyboard focus in the combobox while clicking the list or arrow.
    list.onmousedown = toggle.onmousedown = event => event.preventDefault();
    field.onclick = event => {
      if (search.disabled || event.target.closest('.signer-chip')) return;
      search.focus();
      if (list.hidden) {
        search.select();
        this.show('');
      } else if (toggle.contains(event.target)) this.close();
    };
  }

  setOptions(names) {
    const available = new Set(names);
    this.options = [...available];
    this.setSelection(this.getSelection().filter(name => available.has(name)));
  }

  setSelection(names) {
    this.selected = new Set(this.multiple ? names : names.slice(0, 1));
    this.close();
    this.drawChips();
  }

  getSelection() {
    return [...this.selected];
  }

  setDisabled(disabled) {
    if (disabled) this.close();
    this.search.disabled = this.toggle.disabled = disabled;
    for (const button of this.chips.querySelectorAll('button')) button.disabled = disabled;
  }

  drawChips() {
    this.chips.replaceChildren();
    if (!this.multiple) return;
    for (const name of this.selected) {
      const chip = el('span', null, this.chips);
      chip.className = 'signer-chip badge';
      el('span', name, chip);
      const remove = el('button', null, chip);
      remove.type = 'button';
      remove.disabled = this.search.disabled;
      remove.setAttribute('aria-label', 'Remove ' + name);
      remove.append(studioIcon('close', 14));
      remove.onclick = () => {
        this.search.focus();
        this.choose(name);
      };
    }
  }

  choose(name) {
    if (this.search.disabled) return;
    if (!this.multiple) {
      this.setSelection([name]);
      this.search.select();
    } else {
      if (this.selected.has(name)) this.selected.delete(name);
      else this.selected.add(name);
      this.drawChips();
      this.search.value = '';
      if (!this.list.hidden) this.show('', name);
    }
    this.onChange(this.getSelection());
  }

  show(query, activeName) {
    const needle = query.trim().toLocaleLowerCase();
    this.matches = this.options.filter(name => name.toLocaleLowerCase().includes(needle));
    this.list.replaceChildren();
    for (const [index, name] of this.matches.entries()) {
      const option = el('div', null, this.list);
      option.id = this.list.id + '-' + index;
      option.className = 'dropdown-item';
      option.setAttribute('role', 'option');
      option.setAttribute('aria-selected', String(this.selected.has(name)));
      el('span', name, option);
      option.append(studioIcon('check', 17));
      option.onclick = () => this.choose(name);
    }
    if (!this.matches.length) {
      el('div', 'No matching signers', this.list).className = 'dropdown-item-text';
    }
    this.list.hidden = false;
    this.search.setAttribute('aria-expanded', 'true');
    const current = activeName ?? (!this.multiple && !needle ? this.getSelection()[0] : null);
    this.highlight(Math.max(0, this.matches.indexOf(current)));
  }

  highlight(index) {
    this.list.querySelector('.signer-active')?.classList.remove('signer-active');
    this.search.removeAttribute('aria-activedescendant');
    if (!this.matches.length) return;
    this.active = index;
    const item = this.list.children[index];
    item.classList.add('signer-active');
    this.search.setAttribute('aria-activedescendant', item.id);
    item.scrollIntoView({block:'nearest'});
  }

  close() {
    this.list.hidden = true;
    this.search.setAttribute('aria-expanded', 'false');
    this.search.removeAttribute('aria-activedescendant');
    this.search.value = this.multiple ? '' : this.getSelection()[0] ?? '';
  }

  handleKey(event) {
    if (event.isComposing) return;
    const {key} = event;
    if (key === 'ArrowDown' || key === 'ArrowUp') {
      event.preventDefault();
      if (this.list.hidden) this.show('');
      else if (this.matches.length) {
        const next = this.active + (key === 'ArrowDown' ? 1 : -1);
        this.highlight((next + this.matches.length) % this.matches.length);
      }
    } else if ((key === 'Escape' || key === 'Tab') && !this.list.hidden) {
      if (key === 'Escape') event.preventDefault();
      this.close();
    } else if (key === 'Enter' && !this.list.hidden) {
      event.preventDefault();
      if (this.matches.length) this.choose(this.matches[this.active]);
    } else if (key === 'Backspace' && this.multiple && !this.search.value && this.selected.size) {
      event.preventDefault();
      this.choose(this.getSelection().at(-1));
    }
  }
}
