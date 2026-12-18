const {pickSigner} = require('./simulator-helpers');
const {test,expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');

async function post(request,path,data) {
  const response = await request.post('/api/'+path,{data});
  expect(response.ok(), await response.text()).toBeTruthy();
  return response.json();
}

async function setup(page,request) {
  const code='ROUTE_'+randomUUID().replaceAll('-','');
  const field={key:'amount',label:'Amount',kind:'number',operators:['GT'],options:[],requiredInContext:true,requiredInRule:false};
  const schema=await request.post('/api/schemas',{data:{code,version:1,fields:[field]}});
  expect(schema.ok(),await schema.text()).toBeTruthy();
  const rule = (id,order) => post(request,'rules',{id,code,schemaVersion:1,actor:'maker',
    policy:{name:'Payment',priority:10,criteria:[]},
    workflow:[{id:'flow',type:'Sequence',position:0},...order.map((actor,i)=>({
      id:actor.toLowerCase(),parentId:'flow',type:'Approval',position:i,requirement:{type:'USER',target:actor}
    }))]
  });
  const published = await rule(undefined,['Alice','Bob']);
  const check=await request.post('/api/rules/'+published.id+'/1/publish',{data:{name:'checker'}});
  expect(check.ok(),await check.text()).toBeTruthy();
  const draft = await rule(published.id,['Bob','Alice']);
  const errors = [], writes = [];
  page.on('pageerror',e=>errors.push(e.message));
  page.on('request',req=>{
    if(req.method()==='POST' && /\/api\/approval-requests(?:$|\/[^/]+\/commands$)/.test(req.url())) writes.push(req.url());
  });
  await page.goto('/studio.html');
  await page.locator('#studioNav').getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#type').selectOption({label:code+' v1'});
  const amount=page.locator('#context [data-key="amount"]');
  await amount.fill('50000.000000000000000000000001');
  const submit = async button => {
    const response = page.waitForResponse(r=>r.url().endsWith('/api/approval-simulations'));
    await page.locator(button).click();
    const res = await response;
    expect(res.ok(),await res.text()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
    return res;
  };
  return {code,draft,errors,writes,amount,submit};
}

test('Published simulation keeps exact decimals, records refused attempts and requires reviewed test outcomes',async({page,request})=>{
  const {code,amount,errors,writes,submit} = await setup(page,request);
  await expect(page.locator('#requestResource')).toBeVisible();
  await expect(page.locator('#requestResourceVersion')).toBeVisible();
  await expect(page.locator('#applyRequest')).toBeHidden();
  await expect(page.locator('#simulate')).toBeHidden();
  const started=await submit('#startSimulation');
  expect(started.request().postData()).toContain('50000.000000000000000000000001');
  await expect(amount).toHaveValue('50000.000000000000000000000001');
  await expect(page.locator('#requestBasis')).toContainText('Isolated simulation');
  await expect(page.locator('#requestId')).toHaveValue('');
  await expect(page.locator('#simulate')).toBeHidden();
  await expect(page.getByRole('combobox',{name:'Signers',exact:true})).toBeHidden();
  await pickSigner(page,'Bob');
  await submit('#applyRequest');
  await expect(page.locator('#requestTimeline .command-frame').last()).toContainText('Refused');
  await expect(page.locator('#requestStatus')).toContainText('Pending · version 1');
  for (const actor of ['Alice','Bob']) {
    await pickSigner(page,actor);
    await submit('#applyRequest');
  }
  await expect(page.locator('#requestEvidence')).toContainText('Allocated signatures 2');
  await expect(page.locator('#requestTimeline .command-frame')).toHaveCount(4);
  await page.locator('#reviewSimulation').click();
  await expect(page.locator('#testExpected')).toHaveValue('');
  const actions=page.locator('#testActions .node');
  await expect(actions).toHaveCount(3);
  await expect(actions.first().getByLabel('Expected status')).toHaveValue('');
  await expect(actions.first().getByLabel('Expected outcome')).toHaveValue('');
  await page.locator('#saveTest').click();
  await expect(page.locator('#message')).toContainText('Review the expected decision');
  await page.locator('#testName').fill(code);
  await page.locator('#testSuite').fill(code);
  await page.locator('#testExpected').selectOption('true');
  for(const [index,status] of ['Pending','InProgress','Approved'].entries()){
    await actions.nth(index).getByLabel('Expected status').selectOption(status);
    await actions.nth(index).getByLabel('Expected outcome').selectOption(index===0?'Refused':'Accepted');
  }
  await page.locator('#saveTest').click();
  await page.locator('#testCases > div').filter({hasText:code}).getByRole('button',{name:'Run case'}).click();
  await expect(page.locator('#businessTestResults')).toContainText('1/1 passed');
  await expect(page.locator('#businessTestResults')).toContainText('Command timeline');
  expect(writes).toEqual([]);
  expect(errors).toEqual([]);
});

test('Comparison exposes changed intermediate steps without saving requests or replacing the draft',async({page,request})=>{
  const {draft,errors,writes,submit} = await setup(page,request);
  await page.locator('#studioNav').getByRole('button',{name:'Approval Policies',exact:true}).click();
  const card = page.locator('#rules .policy-card[data-version="2"]').filter({hasText:'Payment'});
  const toggle = card.locator('.policy-toggle');
  if (await toggle.getAttribute('aria-expanded') === 'false') await toggle.click();
  await card.getByRole('button',{name:'Open in simulator'}).click();
  await expect(page.locator('#simulationDraft')).toHaveValue(draft.id+'/'+draft.version);
  await submit('#startSimulation');
  await pickSigner(page,'Bob');
  await submit('#applyRequest');
  await page.locator('#compareSimulation').click();
  const differences=page.locator('#requestComparison');
  await expect(differences).toContainText('0 · start · Changed');
  await expect(differences).toContainText('Draft · InProgress · Accepted');
  await expect(differences).toContainText('Published · Pending · Refused');
  await expect(page.locator('#requestStatus')).toContainText('InProgress · version 2 · Draft simulation');
  await expect(page.locator('#requestStep')).toHaveValue(/\/2\/alice$/);
  await page.locator('#reviewSimulation').click();
  await expect(page.locator('#testDraft')).toHaveValue(draft.id+'/'+draft.version);
  await expect(page.locator('#testActions').getByLabel('Approval step')).toHaveValue('bob');
  expect(writes).toEqual([]);
  expect(errors).toEqual([]);
});

test('Historical verification stays read-only and separate from reloading a saved request',async({page,request})=>{
  const {errors,writes} = await setup(page,request);
  await page.locator('#savedRequests').click();
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestBasis')).toContainText('Saved request');
  await pickSigner(page,'Alice');
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  const id = await page.locator('#requestId').inputValue();
  let release;
  const waiting = new Promise(resolve=>release=resolve);
  await page.route('**/api/rules',async route=>{
    await waiting;
    await route.continue();
  },{times:1});
  await page.reload();
  await page.locator('#studioNav').getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);
  await expect(page.locator('#loadRequest')).toBeDisabled();
  await expect(page.locator('#replayHistory')).toBeDisabled();
  release();
  await page.locator('#replayHistory').click();
  await expect(page.locator('#requestBasis')).toContainText('Verified historical replay');
  await expect(page.locator('#requestTimeline .command-frame')).toHaveCount(2);
  await expect(page.locator('#applyRequest')).toBeDisabled();
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestBasis')).toContainText('Saved request');
  await expect(page.locator('#applyRequest')).toBeEnabled();
  expect(writes).toHaveLength(2);
  expect(errors).toEqual([]);
});

test('Late simulation cannot replace edited context',async({page,request})=>{
  const {amount,errors,writes} = await setup(page,request);
  let release;
  const delayed = new Promise(resolve=>release=resolve);
  await page.route('**/api/approval-simulations',async route=>{
    const response = await route.fetch();
    await delayed;
    await route.fulfill({response});
  });
  const pending = page.waitForRequest('**/api/approval-simulations');
  await page.locator('#startSimulation').click();
  await pending;
  await amount.fill('25000');
  release();
  await expect(page.locator('#startSimulation')).toBeEnabled();
  await expect(amount).toHaveValue('25000');
  await expect(page.locator('#requestStatus')).toBeEmpty();
  await expect(page.locator('#applyRequest')).toBeDisabled();
  expect(writes).toEqual([]);
  expect(errors).toEqual([]);
});
