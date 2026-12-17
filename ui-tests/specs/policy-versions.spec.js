const {test, expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');

async function openVersions(page, request) {
  const code = 'VERSIONS_' + randomUUID().replaceAll('-', '');
  const post = async (path, data) => {
    const response = await request.post('/api/' + path, {data});
    expect(response.ok(), await response.text()).toBeTruthy();
    return response;
  };
  await post('schemas', {code, version:1, fields:[
    {key:'amount', label:'Amount EUR', kind:'number', operators:['BETWEEN'], options:[],
      requiredInContext:true, requiredInRule:true}
  ]});
  const criteria = [{key:'amount', op:'BETWEEN', values:[0,100000]}];
  const base = {code, schemaVersion:1, actor:'maker'};
  const expression = {type:'AND', children:[{type:'USER',target:'Alice'}, {type:'USER',target:'Bob'}]};
  const original = await post('rules', {...base, policy:{name:'Standard payments', priority:10, criteria, expression}});
  const {id} = await original.json();
  await post('rules/' + id + '/1/publish', {name:'checker'});

  const approval = (id, target) => ({id, type:'Approval', requirement:{type:'N_OF', target, n:1}});
  const condition = {semanticsVersion:2, mode:'conditional',
    expression:{kind:'comparison', fieldKey:'amount', op:'BETWEEN', values:[0,10000]}};
  const root = {id:'route', label:'Route by amount', type:'Decision', decision:{
    mode:'ExclusiveMatch', branches:[{condition, workflow:approval('standard','Treasury')}],
    onNoMatch:{kind:'Workflow', workflow:approval('fallback','CEO')}
  }};
  await post('rules', {...base, id, policy:{name:'Payment approval by amount', priority:100, criteria},
    executionDocument:JSON.stringify({version:1, root})});

  const writes = [];
  page.on('request', r => {
    if (r.method() !== 'GET' && /\/api\/(rules|approval-requests)(\/|$)/.test(r.url())) writes.push(r.url());
  });
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  await page.getByRole('button', {name:'Approval Policies'}).click();
  await page.locator('#type').selectOption({label:code + ' v1'});
  await expect(page.locator('#message')).toHaveText('OK');
  const cards = page.locator('#rules .policy-card');
  const draft = cards.and(page.locator('[data-version="2"][data-status="Draft"]'));
  const published = cards.and(page.locator('[data-version="1"][data-status="Published"]'));
  return {cards, draft, published, writes};
}

async function details(card) {
  const toggle = card.locator('.policy-toggle');
  if (await toggle.getAttribute('aria-expanded') === 'false') await toggle.click();
  const canvas = card.locator('.policy-canvas');
  await expect(canvas).toBeVisible();
  await expect(canvas.locator('input,select,textarea,[contenteditable=true],[draggable=true]')).toHaveCount(0);
  return canvas;
}

test('Rule versions filter and preview saved decisions and combinations without editing them', async ({page,request}) => {
  const {cards,draft,published,writes} = await openVersions(page, request);
  await expect(page.locator('#versionsTab')).toHaveAttribute('aria-selected','true');
  await expect(page.locator('#name')).toBeHidden();
  await expect(cards).toHaveCount(2);
  await expect(cards.first().locator('.policy-toggle')).toHaveAttribute('aria-expanded','true');
  await expect(draft).toContainText('Payment approval by amount');
  await expect(published).toContainText('Standard payments');
  const flow = await details(draft);
  await expect(flow.locator('[data-kind=Decision]')).toContainText('Route by amount');
  await expect(flow.locator('.pd-condition').first()).toContainText('10,000');
  await expect(flow.locator('[data-id=standard]')).toContainText('Treasury');
  await expect(flow.locator('.pd-fallback')).toContainText('CEO');
  await draft.locator('.policy-expand').click();
  const dialog = page.locator('#policyDialog');
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('Route by amount');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  await page.locator('#policySearch').fill('STANDARD');
  await expect(cards.filter({visible:true})).toHaveCount(1);
  const combination = await details(published);
  await expect(combination.locator('.signature-operator')).toHaveText('AND');
  await expect(combination.locator('.signature-leaf strong')).toHaveText(['Alice','Bob']);
  await page.locator('#policyStatus').selectOption('Draft');
  await expect(cards.filter({visible:true})).toHaveCount(0);
  await page.locator('#policySearch').clear();
  await expect(draft).toBeVisible();
  await expect(published).toBeHidden();
  expect(writes).toEqual([]);
});

test('Switching tabs preserves the edited workflow and keeps the saved card unchanged', async ({page,request}) => {
  const {draft,writes} = await openVersions(page,request);
  await draft.getByRole('button',{name:'Load as new version'}).click();
  await expect(page.locator('#designerTab')).toHaveAttribute('aria-selected','true');
  await expect(page.locator('#rules')).toBeHidden();
  const label = page.locator('#studioProperties').getByLabel('Step label');
  await expect(label).toHaveValue('Route by amount');
  await label.fill('Unsaved change');
  await page.locator('#versionsTab').click();
  const flow = await details(draft);
  await expect(flow).toContainText('Route by amount');
  await expect(flow).not.toContainText('Unsaved change');
  await page.locator('#designerTab').click();
  await expect(label).toHaveValue('Unsaved change');
  expect(writes).toEqual([]);
});

test('Keyboard tabs and a cancelled replacement keep the current combination draft intact', async ({page,request}) => {
  const {published,draft,writes} = await openVersions(page,request);
  await details(published);
  await published.getByRole('button',{name:'Load as new version'}).click();
  await page.locator('#name').fill('Pending combination');
  await page.locator('#designerTab').press('ArrowLeft');
  await expect(page.locator('#versionsTab')).toBeFocused();
  page.once('dialog', d=>d.dismiss());
  await draft.getByRole('button',{name:'Load as new version'}).click();
  await expect(page.locator('#versionsTab')).toHaveAttribute('aria-selected','true');
  await page.locator('#versionsTab').press('End');
  await expect(page.locator('#designerTab')).toBeFocused();
  await expect(page.locator('#name')).toHaveValue('Pending combination');
  await expect(page.locator('#tree').getByLabel('Signature rule').first()).toHaveValue('AND');
  expect(writes).toEqual([]);
});
