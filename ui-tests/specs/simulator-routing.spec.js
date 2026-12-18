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
