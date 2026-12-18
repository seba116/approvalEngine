// The list reads stored versions. Only an explicit load or new rule replaces the
// draft. Switching tabs just hides the other panel, including pending edits.
class PolicyVersions {
  constructor() {
    this.tab = 'versions';
    this.tabs = ['versions', 'designer'];
    this.expanded = new Set();
    document.querySelector('.studio-nav h2').prepend(studioIcon('brand', 38));
    document.querySelector('.studio-mode').prepend(studioIcon('mode', 21));
    document.querySelector('.policy-search').prepend(studioIcon('search', 21));
    document.querySelector('#checkerSettings summary').prepend(studioIcon('approve', 20));
    for (const [id,icon] of Object.entries({
      versionsTab:'layers',designerTab:'edit',newRule:'plus',designerNewRule:'plus'
    })) $(id).prepend(studioIcon(icon,22));

    for (const name of this.tabs) {
      const tab = $(name+'Tab');
      tab.onclick = () => this.select(name);
      tab.onkeydown = event => {
        if (!['ArrowLeft','ArrowRight','Home','End'].includes(event.key)) return;
        event.preventDefault();
        const next = event.key === 'Home' ? 'versions' : event.key === 'End' ? 'designer' :
          this.tabs.find(t => t !== name);
        if (!$(next+'Tab').disabled) {
          this.select(next);
          $(next+'Tab').focus();
        }
      };
    }
    $('policySearch').oninput = $('policyStatus').onchange = () => {
      this.expanded.clear();
      this.autoExpand = true;
      this.render();
    };
    $('policyDialog').querySelector('button').onclick = () => $('policyDialog').close();
    $('policyDialog').onclose = () => $('policyDialogBody').replaceChildren();
    document.addEventListener('click', event => {
      const open = document.querySelector('.version-options[open]');
      if (open && !open.contains(event.target)) open.open = false;
    });
  }

  show(active) {
    this.active = active;
    document.body.classList.toggle('policies-page', active);
    $('policyTabs').hidden = !active;
    this.select(this.tab);
  }

  select(name) {
    this.tab = name;
    const design = name === 'designer';
    const flow = $('flowSelector');
    if (!this.active) $('studioHeader').append(flow);
    else $(design ? 'designerFlow' : 'versionsFlow').append(flow);
    this.updateExpand();
    $('policyVersions').hidden = !this.active || design;
    $('policyDesigner').hidden = !this.active || !design;
    for (const key of this.tabs) {
      const tab = $(key+'Tab');
      tab.setAttribute('aria-selected',String(name === key));
      tab.tabIndex = name === key ? 0 : -1;
      tab.classList.toggle('active',name === key);
    }
    this.updateLegacy();
  }

  updateExpand(workflow = !!directWorkflowPolicy) {
    const visible = this.active && this.tab === 'designer' && workflow;
    if (!visible && document.body.classList.contains('designer-expanded')) setDesignerExpanded(false);
    $('expandDesigner').hidden = !visible;
  }

  updateLegacy() {
    const details = $('legacyWorkflowDetails');
    details.closest('section').hidden = !this.active || this.tab !== 'versions' || !!directWorkflowPolicy ||
      !(details.open || new URLSearchParams(location.search).has('legacy'));
  }

  resetFilters() {
    $('policySearch').value = '';
    $('policyStatus').value = 'active';
    this.expanded.clear();
    this.autoExpand = true;
  }

  reveal(saved) {
    this.resetFilters();
    this.expanded.add(saved.id + '/' + saved.version);
  }

  render() {
    const host = $('rules');
    const code = current()?.code;
    if (this.code !== code) {
      this.code = code;
      this.resetFilters();
    }
    host.replaceChildren();
    const search = $('policySearch').value.trim().toLowerCase();
    const status = $('policyStatus').value;
    const rows = [];
    for (const r of ruleRows) {
      if (!code || r.code !== code) continue;
      if (status === 'active' && ['Retired','Superseded'].includes(r.status)) continue;
      if (status !== 'active' && status !== 'all' && status !== r.status) continue;
      const p = exactJson(r.json);
      if (search && !(p.name + ' v' + r.version).toLowerCase().includes(search)) continue;
      rows.push({r,p,key:r.id+'/'+r.version});
    }
    // A draft is the most useful version to inspect first. Preserve the server
    // order within the remaining versions and keep the user's expansion state.
    rows.sort((a,b) => Number(b.r.status === 'Draft') - Number(a.r.status === 'Draft'));
    $('rulesScope').textContent = rows.length + ' rule versions · ' + (code || 'No schema selected') +
      ' · all schema versions';
    $('checkerSettings').hidden = authenticatedSession?.mode !== 'Demo' || !rows.some(({r}) => r.status === 'Draft');
    $('newRule').disabled = !code || !allows('EditPolicy');
    $('designerNewRule').disabled = $('designerTab').disabled = $('newRule').disabled;
    if (!rows.length) {
      const filtered = search || !['active','all'].includes(status);
      el('p', !code ? 'Choose an approval flow to see its policies.' : filtered ?
        'No versions match these filters.' : 'No rules for this flow.',host).className = 'policy-empty';
      return;
    }
    if (this.autoExpand && !rows.some(row => this.expanded.has(row.key))) this.expanded.add(rows[0].key);
    this.autoExpand = false;
    rows.forEach((row,i) => this.card(host,row,i));
  }

  card(host,{r,p,key},index) {
    const schema = schemas.find(s => s.code === r.code && s.version === r.schemaVersion);
    const execution = r.executionDocument && exactJson(r.executionDocument);
    const workflow = !!(execution?.root || r.workflow?.length);
    const card = el('div',null,host);
    card.className = 'card policy-card';
    card.dataset.version = r.version;
    card.dataset.status = r.status;
    const header = el('div',null,card);
    header.className = 'version-header';
    const mark = el('span',null,header);
    mark.className = workflow ? 'rule-mark' : 'rule-mark combination-mark';
    mark.append(studioIcon(workflow ? 'workflow' : 'layers',28));
    const identity = el('div',null,header);
    identity.className = 'version-identity';
    const title = el('div',null,identity);
    title.className = 'version-title';
    el('h2',p.name,title);
    title.append(' ');
    el('span','v'+r.version,title).className = 'badge version-number';
    const badge = el('span',r.status,title);
    badge.className = 'badge policy-status';
    badge.dataset.status = r.status;
    const meta = el('div',null,identity);
    meta.className = 'version-meta';
    for (const value of [workflow ? 'Workflow' : 'Combination rule','Priority '+p.priority,'Schema v'+r.schemaVersion])
      el('span',value,meta);

    const actions = el('div',null,header);
    actions.className = 'version-actions';
    const load = button(actions,'Load as new version', () => run(() => this.load(r,schema)));
    load.className = 'btn btn-outline-primary policy-load';
    load.prepend(studioIcon('copy',21));
    if (!schema) load.disabled = true;
    const options = el('details',null,actions);
    options.className = 'version-options';
    const more = el('summary',null,options);
    more.setAttribute('aria-label','More options for '+p.name+' v'+r.version);
    more.className = 'btn btn-outline-secondary';
    more.append(studioIcon('more'));
    options.onkeydown = e => {
      if (e.key === 'Escape') { options.open = false; more.focus(); }
    };
    const menu = el('div',null,options);
    menu.className = 'dropdown-menu show';
    const view = button(menu,'View definition', () => {
      options.open = false;
      more.focus();
      const body = this.dialog(p.name+' · v'+r.version+' · Definition');
      el('pre',JSON.stringify({policy:p,execution,workflow:r.workflow},null,2),body);
    });
    view.className = 'dropdown-item';

    const panel = el('div',null,card);
    panel.id = 'policyDetails-'+index;
    panel.className = 'version-details';
    const toggle = button(actions,'',() => {
      if (panel.hidden) this.expanded.add(key);
      else this.expanded.delete(key);
      display();
    });
    toggle.className = 'btn policy-toggle';
    toggle.setAttribute('aria-controls',panel.id);
    const caption = el('span','View details',toggle);
    toggle.append(studioIcon('down',21));
    const display = () => {
      const open = this.expanded.has(key);
      panel.hidden = load.hidden = options.hidden = !open;
      options.open = false;
      card.classList.toggle('expanded',open);
      toggle.setAttribute('aria-expanded',String(open));
      toggle.setAttribute('aria-label',open ? 'Hide details' : 'View details');
      caption.hidden = open;
      if (open && !panel.childElementCount) this.details(panel,r,p,execution,schema);
    };
    display();
  }

  details(panel,r,p,execution,schema) {
    const heading = el('div',null,panel);
    heading.className = 'version-details-title';
    el('h3','Policy details',heading);
    const lock = el('span','Read-only',heading);
    lock.prepend(studioIcon('lock',18));
    if (execution?.minimumDistinctSignatures != null)
      el('span','Minimum distinct signatures · '+execution.minimumDistinctSignatures,heading);
    const entry = el('div',null,panel);
    entry.className = 'version-entry';
    el('strong','Entry criteria',entry);
    const terms = execution?.entry ? [execution.entry.expression] :
      (p.criteria || []).map(c => ({kind:'comparison',fieldKey:c.key,op:c.op,values:c.values}));
    if (!terms.length) el('code','All requests',entry);
    terms.forEach((term,i) => {
      if (i) el('span','AND',entry);
      el('code',policyCondition(term,schema),entry);
    });

    const canvas = el('div',null,panel);
    canvas.className = 'policy-canvas';
    const draw = host => renderPolicyDiagram(host,r,p,execution,groups);
    const expand = button(canvas,'',() => {
      const body = this.dialog(p.name+' · v'+r.version+' · Read-only');
      const expanded = el('div',null,body);
      expanded.className = 'policy-canvas';
      draw(expanded);
    });
    expand.className = 'btn btn-outline-secondary policy-expand';
    expand.setAttribute('aria-label','Expand diagram');
    expand.append(studioIcon('expand'));
    draw(canvas);

    const footer = el('div',null,panel);
    footer.className = 'version-footer';
    if (schema && allows('Simulate') && ['Published','Draft'].includes(r.status)) {
      const simulate = button(footer,'Open in simulator', () => openPolicySimulation(r,schema));
      simulate.className = 'btn btn-outline-primary';
      simulate.prepend(studioIcon('play',18));
    }
    if (canAttachWorkflow(r) && allows('EditPolicy'))
      button(footer,'Configure order',() => run(() => configureOrder(r))).className = 'btn btn-outline-primary';
    if (['Draft','Published'].includes(r.status)) {
      const label = r.status === 'Draft' ? 'Withdraw draft' : 'Retire policy';
      const retire = button(footer,label,() => run(async () => {
        if (!confirm(label+' · '+p.name+' v'+r.version+'? Historical records will be retained.')) return;
        await api('rules/'+r.id+'/'+r.version+'/retire','POST',{name:$('maker').value});
        await refresh();
      }));
      retire.className = 'btn policy-retire';
    }
    if (r.status === 'Draft') {
      const publish = button(footer,'Publish',() => run(async () => {
        await api('rules/'+r.id+'/'+r.version+'/publish','POST',{name:$('checker').value});
        await refresh();
      }));
      publish.className = 'btn btn-primary';
      publish.prepend(studioIcon('check'));
    }
  }

  dialog(title) {
    const dialog = $('policyDialog');
    $('policyDialogTitle').textContent = title;
    $('policyDialogBody').replaceChildren();
    dialog.showModal();
    return $('policyDialogBody');
  }

  async load(r,schema) {
    if (!schema || !criteriaStudio.canReplacePolicy()) return;
    if (schema !== current() && !criteriaStudio.canReplaceNamed()) return;
    $('type').value = schemas.indexOf(schema);
    await criteriaStudio.connect();
    if (current() !== schema) return;
    // Load a fresh copy. The read-only diagram never holds editable objects.
    const p = JSON.parse(r.json);
    criteriaStudio.reset();
    $('savedCombination').textContent = '';
    editing = r.id;
    $('attachmentNotice').hidden = !(p.expression && r.workflow?.length);
    $('name').value = p.name;
    $('priority').value = p.priority;
    criteria = p.criteria || [];
    root = p.expression || defaultWorkflowRequirement();
    directWorkflowPolicy = null;
    setPolicyMode(false);
    if (r.executionDocument) criteriaStudio.load(exactJson(r.executionDocument));
    renderCriteria();
    renderTree();
    if (!p.expression && r.workflow?.length) {
      directWorkflowPolicy = {};
      workflowRoot = storedWorkflow(structuredClone(r.workflow));
      workflowCounter = Math.max(0,...r.workflow.map(n => Number(n.id.match(/^step-(\d+)$/)?.[1] || 0)));
      studioSelected = workflowRoot.id;
      setPolicyMode(true);
      renderWorkflow();
    }
    renderContext();
    this.select('designer');
    $('name').focus();
  }
}
