const {test, expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');
const {pickSigner, pickSigners} = require('./simulator-helpers');

async function openMixedFlow(page, request) {
  const code = 'SIM_ROUTE_' + randomUUID().replaceAll('-', '');
  async function post(path, data) {
    const response = await request.post('/api/' + path, {data});
    expect(response.ok(), await response.text()).toBeTruthy();
    return response;
  }
  await post('schemas', {code, version:1, fields:[{
    key:'category', label:'Category', kind:'string', operators:['IN'],
    options:['QUICK','REVIEW','EITHER'], requiredInContext:true, requiredInRule:true
  }]});
  const user = target => ({type:'USER', target});
  async function publish(name, values, definition) {
    const criteria = [{key:'category', op:'IN', values}];
    const response = await post('rules', {
      code, schemaVersion:1, actor:'maker',
      policy:{name, priority:10, criteria, expression:definition.expression},
      workflow:definition.workflow
    });
    const {id, version} = await response.json();
    await post('rules/' + id + '/' + version + '/publish', {name:'checker'});
  }
  await publish('Quick approval', ['QUICK','EITHER'], {expression:user('Sarah')});
  await publish('Parallel review', ['REVIEW','EITHER'], {workflow:[
    {id:'reviews', type:'Parallel', position:0},
    {id:'finance', parentId:'reviews', type:'Approval', position:0, requirement:user('Alice')},
    {id:'legal', parentId:'reviews', type:'Approval', position:1, requirement:user('Bob')}
  ]});

  const writes = [];
  page.on('request', req => {
    if (req.method() === 'POST' && new URL(req.url()).pathname.startsWith('/api/approval-requests'))
      writes.push(req.url());
  });
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  await page.getByRole('button', {name:'Simulator', exact:true}).click();
  await page.locator('#type').selectOption({label:code + ' v1'});
  return {
    category:page.locator('#context [data-key="category"]'),
    metadata:page.locator('#requestMetadata'),
    start:page.locator('#startSimulation'),
    simple:page.locator('#simpleRun'),
    workflow:page.locator('#requestRun'),
    writes
  };
}

test('Context selects the simulator and a parallel signer targets their own open step', async ({page, request}) => {
  const {category, metadata, start, simple, workflow, writes} = await openMixedFlow(page, request);
  await category.selectOption('QUICK');
  await expect(metadata).toBeHidden();
  await start.click();
  await expect(simple).toBeVisible();
  await expect(workflow).toBeHidden();
  await expect(metadata).toBeHidden();
  await pickSigners(page, 'Sarah');
  await page.locator('#simulate').click();
  await expect(page.locator('#decision')).toHaveText('Approved (true)');

  await category.selectOption('REVIEW');
  await expect(simple).toBeHidden();
  await expect(metadata).toBeVisible();
  await start.click();
  await expect(workflow).toBeVisible();
  await expect(simple).toBeHidden();
  await expect(page.getByRole('combobox', {name:'Signer', exact:true})).toBeVisible();
  await pickSigner(page, 'Alice');
  await expect(page.locator('#requestStep')).toHaveValue(/\/finance$/);
  await pickSigner(page, 'Bob');
  await expect(page.locator('#requestStep')).toHaveValue(/\/legal$/);
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await expect(page.locator('#requestHistory')).toContainText('Bob');
  const frame = page.locator('#requestTimeline .command-frame').last();
  await expect(frame).toContainText('legal');
  await expect(frame).toContainText('Accepted');
  expect(writes).toEqual([]);
});

test('Equal priority alternatives expose request steps and the unordered signature', async ({page, request}) => {
  const {category, metadata, start, simple, workflow, writes} = await openMixedFlow(page, request);
  await category.selectOption('EITHER');
  await expect(metadata).toBeVisible();
  await start.click();
  await expect(workflow).toBeVisible();
  await expect(simple).toBeHidden();
  await expect(page.locator('#requestSteps')).toContainText('Quick approval');
  await expect(page.locator('#requestSteps')).toContainText('Parallel review');
  await pickSigner(page, 'Sarah');
  await expect(page.locator('#requestStep')).toHaveValue('');
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await expect(page.locator('#requestHistory')).toContainText('Sarah');
  expect(writes).toEqual([]);
});

test('A failed policy lookup never opens the wrong simulator and can be retried', async ({page, request}) => {
  const {category, start, simple, workflow, writes} = await openMixedFlow(page,request);
  await page.route('**/api/approval-simulations', route =>
    route.fulfill({status:503, body:'Policy lookup unavailable'}), {times:1});
  await category.selectOption('REVIEW');
  await expect(page.locator('#simulationError')).toContainText('Policy lookup unavailable');
  await expect(start).toBeDisabled();
  await expect(simple).toBeHidden();
  await page.locator('#retryPreview').click();
  await expect(page.locator('#requestResource')).toBeVisible();
  await start.click();
  await expect(workflow).toBeVisible();
  await expect(page.locator('#applyRequest')).toBeDisabled();
  await pickSigner(page,'Alice');
  await expect(page.locator('#stepImpact')).toContainText('Alice will sign finance');
  await expect(page.locator('#applyRequest')).toBeEnabled();
  expect(writes).toEqual([]);
});

test('Switching from saved requests keeps the simulation independent of its initiator', async ({page, request}) => {
  const {category, start, workflow, writes} = await openMixedFlow(page, request);
  await page.locator('#savedRequests').click();
  await page.locator('#requestActor').clear();
  const savedId = randomUUID();
  await page.locator('#requestId').fill(savedId);
  await expect(page.locator('#requestHint')).toBeVisible();
  await category.selectOption('REVIEW');
  await page.locator('#simulationMode').click();
  await expect(page.locator('#requestActor')).toBeHidden();
  await expect(page.locator('#requestResource')).toBeVisible();
  for (const id of ['requestId', 'loadRequest', 'replayHistory', 'requestHint'])
    await expect(page.locator('#' + id)).toBeHidden();
  await expect(page.locator('#startHelp')).toContainText('audit history');
  const started = page.waitForRequest(r => r.url().endsWith('/api/approval-simulations'));
  await start.click();
  await expect(workflow).toBeVisible();
  expect((await started).postData()).not.toContain(savedId);
  await expect(page.locator('#requestId')).toBeHidden();
  await expect(page.locator('#requestHistory')).toContainText('John');
  await page.locator('#savedRequests').click();
  await expect(page.locator('#requestId')).toHaveValue(savedId);
  await expect(page.locator('#loadRequest')).toBeEnabled();
  expect(writes).toEqual([]);
});

test('Approval flow sits between the simulator heading and input card and follows navigation', async ({page, request}) => {
  const {category, metadata} = await openMixedFlow(page, request);
  const flow = page.locator('#simulationSetup > .sim-heading + #flowSelector');
  const selected = await page.locator('#type').inputValue();
  await expect(flow.locator('#type')).toBeVisible();
  await category.selectOption('REVIEW');
  await expect(metadata).toBeVisible();
  await expect(page.locator('#simulationTitle')).toHaveText('Approval request simulator');
  await expect(page.locator('#flowSelector + #simulationInputs')).toBeVisible();
  const navigate = name => page.locator('#studioNav').getByRole('button',{name,exact:true}).click();
  await navigate('Test Cases');
  await expect(page.locator('#studioHeader #type')).toHaveValue(selected);
  await navigate('Approval Policies');
  await expect(page.locator('#versionsFlow #type')).toHaveValue(selected);
  await navigate('Simulator');
  await expect(flow.locator('#type')).toHaveValue(selected);
  await expect(page.locator('#type')).toHaveCount(1);
});
