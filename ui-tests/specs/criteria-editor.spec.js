const {test, expect} = require('@playwright/test');

// The secure HTTP stack and solver run in SecuredCriteriaEditorTests. Serve the
// actual Studio using deterministic tenant responses here, including late replies.
const tenant = '11111111-1111-4111-8111-111111111111';
const maker = '22222222-2222-4222-8222-222222222222';
const checker = '33333333-3333-4333-8333-333333333333';
const id = '44444444-4444-4444-8444-444444444444';
const rule = '55555555-5555-4555-8555-555555555555';
const pin = {kind:'reference', definitionId:id, version:1};
const amount = value => ({kind:'comparison', fieldKey:'amount', op:'NE', values:[value]});
const condition = expression => ({semanticsVersion:2, mode:'conditional', expression});
const definition = {definitionId:id, version:1, schemaCode:'payment', schemaVersion:1,
  status:'Published', name:'Nonzero', makerPrincipalId:maker, document:condition(amount(0))};
const report = {findings:[], trace:[], references:[], incompleteReason:'None', blocksPublication:false};
const grants = {amount:['NE','BETWEEN','NOT_BETWEEN','IN','EQ'], currency:['EQ','NOT_IN'], vip:['NE','EQ']};
const button = (parent, name) => parent.getByRole('button',{name,exact:true});
const go = (page, name) => button(page.locator('#studioNav'),name).click();
const type = (host,path) => host.getByLabel('Condition type '+path, {exact:true});

async function setup(page, options = {}) {
  const calls = [], errors = [], rules = options.rules || [], definitions = options.definitions || [definition];
  const permissions = options.permissions || ['ReadSchema','ReadPolicy','ReadGroup','EditPolicy','Simulate'];
  let allowed = options.unconfigured ? null : grants;
  page.on('pageerror', error => errors.push(error.message));
  await page.addInitScript(key => sessionStorage.setItem('approvalTenant', key), tenant);
  await page.route('**/auth/session', r => r.fulfill({json:{mode:'Secure',
    principalId:options.checker ? checker : maker, csrf:'token', tenants:[{id:tenant,name:'A',permissions}]}}));
  await page.route('**/api/**', async r => {
    const req = r.request(), path = new URL(req.url()).pathname.slice(5);
    const method = req.method(), body = req.postDataJSON();
    calls.push({path,method,body,raw:req.postData(),headers:req.headers()});
    const ok = json => r.fulfill({json});
    if (path === 'schemas') return ok([1,2].map(version => ({code:'payment',version,fields:[
      {key:'amount',label:'Amount',kind:'number',operators:['EQ'],options:[]},
      {key:'currency',label:'Currency',kind:'string',operators:['EQ'],options:['EUR','USD']},
      {key:'vip',label:'VIP',kind:'boolean',operators:['EQ'],options:[]}
    ]})));
    if (path === 'groups') return ok({CEO:[checker]});
    if (path === 'criteria/permissions') {
      if (method === 'PUT') {allowed=body.permissions;return r.fulfill({status:204});}
      return allowed ? ok({permissions:allowed}) : r.fulfill({status:404});
    }
    if (path === 'criteria') return ok(definitions);
    if (path === 'workflows/inspect') return options.inspect(r,body);
    if (path === 'criteria/analyze') return options.analyze ? options.analyze(r,body) : ok(report);
    if (path === 'criteria/resolve') return options.resolve ? options.resolve(r,body) : ok({document:body.document,references:[]});
    if (path === 'criteria/drafts') {
      const row = {...definition,...body,version:body.definitionId ? 2 : 1,status:'Draft'};
      definitions.push(row);
      return ok(row);
    }
    if (path.startsWith('criteria/'+id)) {
      const row = definitions.find(d => d.version === +path.split('/')[2]);
      return ok(path.endsWith('/publish') ? {...row,status:'Published'} : row);
    }
    if (path === 'rules') {
      if (method === 'GET') return ok(rules);
      const row = {id:rule, code:'payment',schemaVersion:1,status:'Draft',maker,version:rules.length+1,
        json:JSON.stringify(body.policy),executionDocument:body.executionDocument};
      rules.push(row);
      return ok(row);
    }
    if (path.endsWith('/publish')) return r.fulfill({status:200,body:''});
    return r.fulfill({status:400,body:'Unexpected API call '+path});
  });
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  await go(page,'Approval Policies');
  return {calls,errors,rules,entry:page.locator('#entryEditor')};
}

test('Boolean Entry keyboard grouping, exact decimal, reorder, save and reopen the same pinned tree', async ({page}) => {
  const {entry,calls,errors} = await setup(page);
  await page.locator('#designerTab').click();
  await button(page,'Use Boolean Entry').press('Enter');
  await entry.getByLabel('Value 1').fill('9007199254740993.25');
  await type(entry,'1').selectOption('and');
  await button(entry,'Add condition').press('Enter');
  await expect(type(entry,'1.2')).toBeFocused();
  await type(entry,'1.2').selectOption('reference');
  await entry.getByLabel('Published definition').selectOption(id+'/1');
  await entry.getByRole('group',{name:'Condition 1.2',exact:true}).getByRole('button',{name:'Move up'}).press('Enter');
  await expect(type(entry,'1.1')).toBeFocused();
  await type(entry,'1.2').selectOption('not');
  await button(entry,'Structured').click();
  const text = await entry.getByLabel('Criteria JSON').inputValue();
  expect(text).toContain('9007199254740993.25');
  expect(JSON.parse(text).expression.children[0]).toEqual(pin);
  await page.locator('#name').fill('Review');
  await button(page,'Save draft').click();
  await page.locator('#versionsTab').click();
  await expect(button(page,'Load as new version')).toBeVisible();
  const request = calls.find(c=>c.method==='POST' && c.path==='rules');
  expect(request.body.policy.criteria).toEqual([]);
  expect(request.body.executionDocument).toContain('9007199254740993.25');
  expect(request.headers['x-approval-tenant']).toBe(tenant);
  expect(request.headers['x-approval-csrf']).toBe('token');
  await button(page,'Load as new version').click();
  await expect(type(entry,'1.2')).toHaveValue('not');
  await expect(entry.getByLabel('Value 1')).toHaveValue('9007199254740993.25');
  await expect(entry.getByLabel('Published definition')).toHaveValue(id+'/1');
  expect(errors).toEqual([]);
});

test('Structured changes use strict server validation and guard unsaved work', async ({page}) => {
  const {entry,calls,errors} = await setup(page,{resolve:(r,b)=>b.document.expression.children?.length === 0 ?
    r.fulfill({status:400,body:'Empty group'}) : r.fulfill({json:{}})});
  await page.locator('#designerTab').click();
  await button(page,'Use Boolean Entry').click();
  await button(entry,'Structured').click();
  const json = entry.getByLabel('Criteria JSON');
  await json.fill('{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","children":[]}}');
  await button(entry,'Apply JSON').click();
  await expect(entry.getByRole('status')).toContainText('Empty group');
  await button(page,'Save draft').click();
  await expect(page.locator('#message')).toContainText('Apply or discard');
  expect(calls.some(c=>c.method==='POST' && c.path==='rules')).toBe(false);
  await json.fill(JSON.stringify(condition({kind:'or',children:[amount(5),pin]})));
  await button(entry,'Apply JSON').click();
  await expect(type(entry,'1')).toHaveValue('or');
  await go(page,'Schemas');
  await go(page,'Approval Policies');
  await page.locator('#designerTab').click();
  page.once('dialog',d=>d.dismiss());
  await page.locator('#type').selectOption('1');
  await expect(page.locator('#type')).toHaveValue('0');
  await expect(entry.getByLabel('Value 1')).toHaveValue('5');
  expect(errors).toEqual([]);
});

test('Stale analysis cannot replace a newer Unknown trace or verified example', async ({page}) => {
  let release, started;
  const wait = new Promise(resolve=>release=resolve);
  const early = new Promise(resolve=>started=resolve);
  const {entry,errors} = await setup(page,{analyze:async (r,b)=>{
    if (b.document.expression.values[0] === 1) {
      started();
      await wait;
      return r.fulfill({json:{...report,blocksPublication:true}});
    }
    return r.fulfill({json:{...report,trace:[{path:'$/expression',result:'Unknown'}],
      findings:[{kind:'CoverageGap',certainty:'Proven',severity:'Warning',subject:'Entry',witness:{amount:4}}]}});
  }});
  await page.locator('#designerTab').click();
  await button(page,'Use Boolean Entry').click();
  await entry.getByLabel('Value 1').fill('1');
  await button(entry,'Validate criteria').click();
  await early;
  await entry.getByLabel('Value 1').fill('2');
  await entry.getByText('Compare and test').click();
  await entry.getByLabel('Compare with').selectOption(id+'/1');
  await button(entry,'Run test').click();
  await expect(entry.getByRole('status')).toContainText('Unknown');
  const response = page.waitForResponse('**/api/criteria/analyze');
  release();
  await (await response).finished();
  await expect(entry.getByRole('status')).toContainText('Unknown');
  await expect(entry.locator('pre')).toContainText('Verified example');
  await button(entry,'Test this example').click();
  await expect(entry.getByLabel(/Test context/)).toHaveValue('{"amount":4}');
  await entry.getByLabel('Value 1').fill('3');
  await expect(entry.locator('pre')).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('Reusable version uses typed grants, inclusive ranges and multi-value options', async ({page}) => {
  const {calls,errors} = await setup(page);
  await go(page,'Reusable Criteria');
  await button(page,'Open as new version').click();
  const editor = page.locator('#criteriaDraft');
  await expect(editor.getByLabel('Operator').locator('option')).toHaveText(grants.amount);
  await editor.getByLabel('Operator').selectOption('NOT_BETWEEN');
  const infinity = button(editor,'Unlimited upper bound');
  await expect(infinity).toHaveAttribute('aria-pressed','true');
  await expect(editor.getByLabel('Upper bound',{exact:true})).toBeDisabled();
  await infinity.click();
  await editor.getByLabel('Upper bound',{exact:true}).fill('100');
  await infinity.click();
  await expect(editor.getByLabel('Upper bound',{exact:true})).toHaveValue('∞');
  await infinity.click();
  await expect(editor.getByLabel('Upper bound',{exact:true})).toHaveValue('100');
  await type(editor,'1').selectOption('or');
  await button(editor,'Add condition').click();
  await editor.getByLabel('Field').last().selectOption('currency');
  await editor.getByLabel('Operator').last().selectOption('NOT_IN');
  await editor.getByLabel('Value 1').selectOption('EUR');
  await button(editor,'Add value').click();
  await editor.getByLabel('Value 2').selectOption('USD');
  await button(editor,'Save criteria draft').click();
  await expect(editor.getByRole('status').last()).toContainText('Saved draft v2');
  const saved = calls.find(c=>c.path==='criteria/drafts').body;
  expect(saved.definitionId).toBe(id);
  expect(saved.document.expression.children).toEqual([
    {kind:'comparison',fieldKey:'amount',op:'NOT_BETWEEN',values:[0,100]},
    {kind:'comparison',fieldKey:'currency',op:'NOT_IN',values:['EUR','USD']}
  ]);
  await expect(button(page,'Publish definition')).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('Checker can inspect and publish a saved version without edit controls', async ({page}) => {
  const {calls,errors} = await setup(page,{checker:true,permissions:['ReadPolicy','PublishPolicy'],
    definitions:[{...definition,status:'Draft'}]});
  await go(page,'Reusable Criteria');
  await expect(button(page,'New definition')).toBeHidden();
  await expect(button(page,'Open as new version')).toHaveCount(0);
  await page.getByText('Inspect definition').click();
  await expect(page.locator('#criteriaCatalogue pre')).toContainText('amount');
  page.once('dialog',d=>d.accept());
  await button(page,'Publish definition').click();
  await expect(page.locator('#criteriaCatalogue .policy-status')).toHaveText('Published');
  expect(calls.find(c=>c.path.endsWith('/publish')).path).toBe('criteria/'+id+'/1/publish');
  expect(errors).toEqual([]);
});

test('In-Flow uses the same model and preserves workflow and fallback on revision', async ({page}) => {
  const {calls,errors} = await setup(page);
  await page.locator('#designerTab').click();
  await page.locator('#name').fill('Flow');
  await page.locator('#designPolicyWorkflow').click();
  await button(page,'Add In-Flow condition').click();
  const guard = page.locator('#guardEditor');
  await type(guard,'1').selectOption('reference');
  await guard.getByLabel('Published definition').selectOption(id+'/1');
  await button(guard,'Validate criteria').click();
  await expect(guard.getByRole('status')).toContainText('Checked');
  expect(calls.find(c=>c.path==='criteria/analyze').body.usage).toBe('inFlow');
  await page.locator('#workflowSave').click();
  await page.locator('#saveWorkflow').click();
  await page.locator('#versionsTab').click();
  await button(page,'Load as new version').click();
  const branch = page.locator('#branchEditors');
  await expect(branch.getByLabel('Published definition')).toHaveValue(id+'/1');
  await type(branch,'1').selectOption('not');
  await page.locator('#workflowSave').click();
  await page.locator('#savePlan').click();
  await page.locator('#versionsTab').click();
  await expect(page.locator('#rules .policy-card')).toHaveCount(2);
  const [a,b] = calls.filter(c=>c.path==='rules' && c.method==='POST').map(c=>JSON.parse(c.body.executionDocument));
  expect(a.root.decision.onNoMatch.kind).toBe('Error');
  a.root.decision.branches[0].condition = condition({kind:'not',child:pin});
  expect(b).toEqual(a);
  expect(errors).toEqual([]);
});

test('Secure schema setup requires explicit operator choices', async ({page}) => {
  const {calls,errors} = await setup(page,{unconfigured:true,permissions:['ReadSchema','ManageSchema','EditPolicy','ReadPolicy']});
  await page.locator('#designerTab').click();
  await expect(button(page,'Use Boolean Entry')).toBeHidden();
  await go(page,'Reusable Criteria');
  await page.getByRole('group',{name:/Amount/}).getByLabel('NE',{exact:true}).check();
  await expect(page.getByRole('group',{name:/VIP/}).getByLabel('GT')).toHaveCount(0);
  page.once('dialog',d=>d.accept());
  await button(page,'Set V2 permissions').click();
  await expect(button(page,'New definition')).toBeVisible();
  expect(calls.find(c=>c.method==='PUT').body.permissions).toEqual({amount:['NE']});
  expect(errors).toEqual([]);
});

test('Legacy AND stays flat until converted and a nested revision preserves its pinned fallback', async ({page}) => {
  const legacy = {id:rule, code:'payment',schemaVersion:1,status:'Published',maker,version:1,
    json:JSON.stringify({name:'Existing',priority:10,criteria:[{key:'amount',op:'EQ',values:[20]}],
      expression:{type:'N_OF',target:'CEO',n:1}})};
  const step = key => ({id:key,type:'Approval',requirement:{type:'N_OF',target:'CEO',n:1}});
  const existing = {version:1,minimumDistinctSignatures:1,entry:condition(pin),
    root:{id:'outer',type:'Decision',decision:{mode:'FirstMatch',branches:[
      {condition:condition(amount(3)),workflow:step('primary')}],
      onNoMatch:{kind:'Workflow',workflow:{id:'inner',type:'Decision',decision:{
        mode:'ExclusiveMatch',branches:[{condition:condition(pin),workflow:step('backup')}],onNoMatch:{kind:'Error'}
      }}}}}};
  const nested = {...legacy,version:2,json:JSON.stringify({name:'Nested',priority:7,criteria:[]}),
    executionDocument:JSON.stringify(existing)};
  const {entry,calls,errors} = await setup(page,{rules:[legacy,nested]});
  await button(page.locator('.policy-card[data-version="1"]'),'Load as new version').click();
  await expect(page.locator('#name')).toHaveValue('Existing');
  await expect(entry).toBeEmpty();
  page.once('dialog',d=>d.accept());
  await button(page,'Use Boolean Entry').click();
  await expect(type(entry,'1')).toHaveValue('and');
  await expect(entry.getByLabel('Value 1')).toHaveValue('20');
  await page.locator('#versionsTab').click();
  page.once('dialog',d=>d.accept());
  const second = page.locator('.policy-card[data-version="2"]');
  await button(second,'View details').click();
  await button(second,'Load as new version').click();
  const inner = page.getByRole('group',{name:/inner · ExclusiveMatch/});
  await expect(inner.getByLabel('Published definition')).toHaveValue(id+'/1');
  await type(inner,'1').selectOption('not');
  await page.locator('#workflowSave').click();
  await page.locator('#savePlan').click();
  await page.locator('#versionsTab').click();
  await expect(page.locator('#rules .policy-card')).toHaveCount(3);
  const post = calls.find(c=>c.method==='POST' && c.path==='rules');
  existing.root.decision.onNoMatch.workflow.decision.branches[0].condition = condition({kind:'not',child:pin});
  expect(JSON.parse(post.body.executionDocument)).toEqual(existing);
  expect(errors).toEqual([]);
});

async function newDecision(page) {
  await page.locator('#newRule').click();
  await page.locator('#name').fill('Review payments');
  await page.locator('#designPolicyWorkflow').click();
  await page.locator('#studioPalette').getByRole('button',{name:/Decision/}).press('Enter');
  return {
    props:page.locator('#studioProperties'), canvas:page.locator('#workflowTree'),
    branches:page.locator('#branchEditors'), save:page.locator('#savePlan')
  };
}

test('Decision keyboard reorder keeps branch conditions, IDs and requirements together across revisions', async ({page}) => {
  const {calls,errors} = await setup(page);
  const {props,canvas,branches,save} = await newDecision(page);
  await expect(save).toBeDisabled();
  await expect(page.locator('#workflowFeedback')).toContainText('explicit On No Match');
  await props.getByLabel('On No Match').selectOption('Error');
  await branches.getByLabel('Value 1').fill('9007199254740993.25');
  await button(props,'Add branch').press('Enter');
  await branches.getByLabel('Value 1').last().fill('0');
  await button(props,'Move up').press('Enter');
  await expect(button(canvas,'Approval · step-2')).toBeFocused();
  await expect(branches.getByLabel('Value 1').first()).toHaveValue('0');
  await button(canvas,'Decision · step-1').click();
  await props.getByLabel('Strategy').selectOption('ExclusiveMatch');
  await page.locator('#workflowMinimum').fill('0');
  await page.locator('#workflowSave').click();
  await save.click();
  await expect(page.locator('#planSaved')).toContainText('Saved draft v1');
  await page.locator('#versionsTab').click();
  await button(page,'Load as new version').click();
  await expect(props.getByLabel('Strategy')).toHaveValue('ExclusiveMatch');
  await expect(branches.getByLabel('Value 1').last()).toHaveValue('9007199254740993.25');
  await expect(page.locator('#workflowMinimum')).toHaveValue('0');
  await page.locator('#workflowSave').click();
  await save.click();
  await expect(page.locator('#planSaved')).toContainText('Saved draft v2');
  const docs = calls.filter(c => c.method==='POST' && c.path==='rules').map(c=>c.body.executionDocument);
  expect(docs[1]).toBe(docs[0]);
  expect(docs[0]).toContain('9007199254740993.25');
  const route = JSON.parse(docs[0]).root.decision;
  expect(route.branches.map(b=>b.workflow.id)).toEqual(['step-2','root']);
  expect(route.branches[1].workflow.requirement).toEqual({type:'N_OF',target:'CEO',n:1});
  expect(errors).toEqual([]);
});

test('Nested editing distinguishes collective backup from Decision Skip and preserves the dedicated workflow', async ({page}) => {
  const {calls,errors} = await setup(page);
  const {props,canvas,branches,save} = await newDecision(page);
  await props.getByLabel('On No Match').selectOption('Skip');
  await branches.getByLabel('Value 1').fill('2');
  await props.getByLabel('Wrap selected step').selectOption('Parallel');
  await props.getByLabel('On All Children Skipped').selectOption('Workflow');
  await button(canvas,'Approval · step-3').click();
  await button(page.locator('#studioPalette'),'Decision').click();
  await props.getByLabel('On No Match').selectOption('Error');
  await type(branches,'1').last().selectOption('reference');
  await branches.getByLabel('Published definition').selectOption(id+'/1');
  await button(canvas,'Parallel · step-2').click();
  page.once('dialog',d=>d.dismiss());
  await props.getByLabel('On All Children Skipped').selectOption('Skip');
  await expect(props.getByLabel('On All Children Skipped')).toHaveValue('Workflow');
  await page.locator('#workflowSave').click();
  await save.click();
  await page.locator('#versionsTab').click();
  await button(page,'Load as new version').click();
  await expect(button(canvas,'Decision · step-4')).toBeVisible();
  await expect(branches.getByLabel('Published definition')).toHaveValue(id+'/1');
  const {root} = JSON.parse(calls.find(c=>c.method==='POST' && c.path==='rules').body.executionDocument);
  expect(root.children).toHaveLength(1);
  expect(root.children[0].decision.onNoMatch.kind).toBe('Skip');
  const backup = root.onAllChildrenSkipped.workflow;
  expect(backup.decision.branches[0]).toMatchObject({condition:condition(pin),workflow:{id:'step-3'}});
  expect(backup.decision.onNoMatch.kind).toBe('Error');
  expect(errors).toEqual([]);
});

test('Route preview shows server findings and ambiguity, discards late results and keeps pending JSON', async ({page}) => {
  let release, staticChecks = 0;
  const delayed = new Promise(resolve => release = resolve);
  const {calls,errors} = await setup(page,{inspect:async (r,body) => {
    // The first static check runs on entry. Hold the manual recheck until the user edits again.
    if (!body.context) {
      if (++staticChecks === 1) return r.fulfill({json:{...report,effectiveMinimum:1,nodes:[]}});
      await delayed;
    }
    return r.fulfill({json:{...report, effectiveMinimum:1,blocksPublication:true,
      findings:[{kind:'Overlap',certainty:'Proven',severity:'BlockPublication',subject:'root',related:'step-2',witness:{amount:4}}],
      outcome:'AmbiguousDecision',nodes:[{id:'step-1',phase:'Error',selection:'NotApplicable',decision:'Ambiguous'}]}});
  }});
  const {props,canvas,branches,save} = await newDecision(page);
  await props.getByLabel('On No Match').selectOption('Skip');
  await props.getByLabel('Strategy').selectOption('ExclusiveMatch');
  await branches.getByLabel('Value 1').fill('1');
  await button(props,'Add branch').click();
  await branches.getByLabel('Value 1').last().fill('0');
  await page.locator('#workflowValidate').click();
  await expect(page.locator('#routeStatus')).toContainText('Checked by the server');
  await page.locator('#routeContext').fill('{"amount":9007199254740993.25}');
  await page.locator('#previewRoute').click();
  await expect(page.locator('#routeStatus')).toContainText('Publication blocked');
  await expect(page.locator('#routeResults')).toContainText('Ambiguous Decision');
  await expect(page.locator('#routeResults')).toContainText('Overlap · Proven');
  const request = calls.find(c=>c.path==='workflows/inspect' && c.body.context);
  expect(request.raw).toContain('9007199254740993.25');
  expect(request.headers['x-approval-tenant']).toEqual(tenant);
  await expect(save).toBeEnabled();
  await page.locator('#checkWorkflow').click();
  await expect.poll(()=>staticChecks).toBe(2);
  await page.locator('#workflowDesign').click();
  await button(branches,'Structured').last().click();
  await branches.getByLabel('Criteria JSON').last().fill('{');
  await button(props,'Move up').click();
  await expect(branches.getByLabel('Criteria JSON').first()).toHaveValue('{');
  const response = page.waitForResponse('**/api/workflows/inspect');
  release();
  await response;
  await expect(save).toBeDisabled();
  await expect(page.locator('#routeResults')).toBeEmpty();
  await go(page,'Reusable Criteria');
  await go(page,'Approval Policies');
  await page.locator('#designerTab').click();
  page.once('dialog', d=>d.dismiss());
  await page.locator('#designerNewRule').click();
  await expect(button(canvas,'Approval · step-2')).toBeVisible();
  page.once('dialog', d=>d.accept());
  await button(branches,'Discard JSON changes').click();
  await expect(save).toBeEnabled();
  page.once('dialog',d=>d.accept());
  await page.locator('#designerNewRule').click();
  await expect(page.locator('#advancedWorkflow')).toBeHidden();
  expect(calls.filter(c=>c.path==='rules' && c.method==='POST')).toEqual([]);
  expect(errors).toEqual([]);
});

test('Routing validation without simulation grant never submits a sample context', async ({page}) => {
  const {calls,errors} = await setup(page,{permissions:['ReadSchema','ReadPolicy','ReadGroup','EditPolicy'],
    inspect:r=>r.fulfill({json:{...report,nodes:[],effectiveMinimum:1,incompleteReason:'Timeout'}})});
  const {props,branches} = await newDecision(page);
  await props.getByLabel('On No Match').selectOption('Workflow');
  await branches.getByLabel('Value 1').fill('2');
  await page.locator('#workflowValidate').click();
  await expect(page.locator('#previewRoute')).toBeHidden();
  await expect(page.locator('#routeStatus')).toContainText('Analysis incomplete · Timeout');
  expect(calls.find(c=>c.path==='workflows/inspect').body.context).toBeUndefined();
  expect(errors).toEqual([]);
});
