const {test, expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');

test('Demo routes an existing approval by amount and reopens the saved Decision without a catalogue', async ({page, request}) => {
  const code = 'ROUTE_DEMO_' + randomUUID().replaceAll('-', '');
  const field = {key:'amount', label:'Amount', kind:'number', operators:['GT'], options:[],
    requiredInContext:true, requiredInRule:false};
  const schema = await request.post('/api/schemas', {data:{code, version:1, fields:[field]}});
  expect(schema.ok(), await schema.text()).toBeTruthy();

  const catalogue = [];
  page.on('request', r => {
    const path = new URL(r.url()).pathname;
    if (path === '/api/criteria' || path.startsWith('/api/criteria/drafts')) catalogue.push(path);
  });
  const openPolicies = async () => {
    await page.goto('/studio.html');
    await expect(page.locator('#message')).toHaveText('OK');
    await expect(page.getByRole('button', {name:'Reusable Criteria'})).toHaveCount(0);
    await page.getByRole('button', {name:'Approval Policies'}).click();
    await page.locator('#type').selectOption({label:code + ' v1'});
    await expect(page.locator('#message')).toHaveText('OK');
  };
  await openPolicies();
  await page.locator('#newRule').click();
  await page.locator('#name').fill('CEO above 50000');
  await page.locator('#tree').getByLabel('Signer group').selectOption('CEO');
  await page.locator('#designPolicyWorkflow').click();
  const props = page.locator('#studioProperties'), canvas = page.locator('#workflowTree');
  const branch = page.locator('#branchEditors');
  await props.getByRole('radio', {name:'Parallel', exact:true}).check();
  await canvas.getByRole('button', {name:'Approval · step-1'}).click();
  await page.locator('#studioPalette').getByRole('button', {name:/^Decision/}).click();
  await expect(branch.locator('option[value="reference"]')).toHaveCount(0);
  await branch.getByLabel('Operator').selectOption('GT');
  await branch.getByLabel('Value 1').fill('50000');
  await props.getByLabel('On No Match').selectOption('Workflow');
  await canvas.getByRole('button', {name:'Approval · step-3'}).click();
  await expect(props.getByLabel('Signature rule')).toHaveValue('N_OF');
  await expect(props.getByLabel('Required signatures')).toHaveValue('1');
  await props.getByLabel('Signer group').selectOption('Treasury');

  await page.locator('#workflowValidate').click();
  for (const [amount, active] of [[49999.99,'step-3'], [50000,'step-3'], [50000.01,'step-1']]) {
    await page.locator('#routeContext').fill(JSON.stringify({amount}));
    await page.locator('#previewRoute').click();
    const approvals = page.locator('#routeResults .route-state').filter({hasText:/Active/})
      .getByRole('button', {name:/Select step step-[13]$/});
    await expect(approvals).toHaveText([active]);
  }
  await page.locator('#workflowSave').click();
  await page.locator('#savePlan').click();
  await expect(page.locator('#planSaved')).toContainText('Saved draft v1');
  await openPolicies();
  await page.locator('#rules').getByRole('button', {name:'Load as new version'}).click();
  await expect(branch.getByLabel('Value 1')).toHaveValue('50000');
  await expect(branch.getByLabel('Operator')).toHaveValue('GT');
  await expect(canvas.locator('.signature-leaf strong')).toHaveText(['1 OF CEO','1 OF Treasury']);
  expect(catalogue).toEqual([]);
});
