const {test, expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');

async function designer(page, request) {
  const code = 'STAGES_' + randomUUID().replaceAll('-', '');
  const field = {key:'amount', label:'Amount', kind:'number', operators:['GT'], options:[],
    requiredInContext:true, requiredInRule:false};
  const schema = await request.post('/api/schemas', {data:{code, version:1, fields:[field]}});
  expect(schema.ok(), await schema.text()).toBeTruthy();
  const open = async () => {
    await page.goto('/studio.html');
    await expect(page.locator('#message')).toHaveText('OK');
    await page.getByRole('button', {name:'Approval Policies'}).click();
    await page.locator('#type').selectOption({label:code + ' v1'});
    await expect(page.locator('#message')).toHaveText('OK');
  };
  await open();
  await page.locator('#newRule').click();
  await page.locator('#name').fill('Payment review');
  await page.locator('#tree').getByLabel('Signer group').selectOption('CEO');
  await page.locator('#designPolicyWorkflow').click();
  return {open, props:page.locator('#studioProperties'), tree:page.locator('#workflowTree')};
}

test('Review is read-only, preserves selection and saves labels exactly once on confirmation', async ({page,request}) => {
  const {open,props,tree} = await designer(page, request);
  const writes = [];
  page.on('request', req => {
    if (req.method() === 'POST' && !req.url().endsWith('/workflows/inspect')) writes.push(req);
  });
  const label = props.getByLabel('Step label');
  await expect(page.locator('#workflowDesign')).toHaveAttribute('aria-current','step');
  await label.fill('Direction générale');
  await props.getByRole('radio',{name:'Sequence'}).check();
  await label.fill('Paiement');
  await tree.getByRole('button',{name:'Approval · Direction générale'}).click();
  await expect(props.locator('.step-id')).toContainText('step-1');
  await page.locator('#toValidation').click();
  await expect(page.locator('#workflowValidate')).toHaveAttribute('aria-current','step');
  await expect(page.locator('#policyFields')).toBeHidden();
  await expect(page.locator('#workflowEdit')).toBeHidden();
  const review = page.locator('#reviewTree');
  await expect(review.locator('input,button,select,textarea,[draggable=true]')).toHaveCount(0);
  await expect(review).toContainText('Approval · Direction générale');
  await expect(page.locator('#routeStatus')).toContainText('Checked by the server');
  await page.locator('#routeContext').fill('{');
  await page.locator('#previewRoute').click();
  await expect(page.locator('#routeStatus')).toContainText('Workflow validation error');
  const context = '{"amount":100}';
  await page.locator('#routeContext').fill(context);
  await page.locator('#previewRoute').click();
  await expect(review.locator('[data-kind=Approval] > .preview-phase')).toHaveText('Active');
  await page.locator('#toSave').click();
  await expect(page.locator('#workflowSave')).toHaveAttribute('aria-current','step');
  await expect(page.locator('#workflowInspection')).toBeHidden();
  await expect(page.locator('#reviewCheck')).toContainText('Checked by the server');
  const save = page.getByRole('button',{name:'Save workflow draft',exact:true});
  await expect(save).toHaveCount(1);
  await page.locator('#backToDesign').click();
  await expect(label).toHaveValue('Direction générale');
  await expect(props.getByLabel('Signer group')).toHaveValue('CEO');
  await label.fill('Trésorerie');
  await props.getByLabel('Signer group').selectOption('Treasury');
  await page.locator('#workflowValidate').click();
  await expect(page.locator('#routeContext')).toHaveValue(context);
  await expect(review.locator('.preview-phase')).toHaveCount(0);
  await expect(review).toContainText('Trésorerie');
  await expect(page.locator('#routeStatus')).toContainText('Checked by the server');
  await page.locator('#workflowSave').click();
  expect(writes).toHaveLength(0);
  await save.click();
  await expect(page.locator('#planSaved')).toContainText('Saved draft v1');
  await expect(save).toBeDisabled();
  expect(writes.map(r=>new URL(r.url()).pathname)).toEqual(['/api/rules']);
  const root = JSON.parse(writes[0].postDataJSON().executionDocument).root;
  expect(root).toMatchObject({label:'Paiement', children:[{id:'step-1', label:'Trésorerie'}]});
  await open();
  await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
  await expect(label).toHaveValue('Paiement');
  await tree.getByRole('button',{name:'Approval · Trésorerie'}).click();
  await expect(props.getByLabel('Signer group')).toHaveValue('Treasury');
  await label.fill('');
  await expect(tree.getByRole('button',{name:'Approval · step-1'})).toBeVisible();
});

test('Invalid edits block saving and can be fixed in place before reviewing again', async ({page, request}) => {
  const {props} = await designer(page, request);
  await page.locator('#workflowMinimum').fill('-1');
  await page.locator('#workflowValidate').click();
  await expect(page.locator('#routeStatus')).toContainText('nonnegative whole signature minimum');
  await expect(page.locator('#previewRoute')).toBeDisabled();
  await page.locator('#workflowSave').click();
  await expect(page.locator('#reviewIssue')).toContainText('nonnegative whole signature minimum');
  await expect(page.locator('#saveWorkflow')).toBeDisabled();
  await page.locator('#backToDesign').click();
  await page.locator('#workflowMinimum').fill('2');
  await props.getByLabel('Required signatures').fill('2');
  await page.locator('#workflowValidate').click();
  await expect(page.locator('#routeStatus')).toContainText('Effective signature minimum 2');
  await page.locator('#toSave').click();
  await expect(page.locator('#reviewIssue')).toBeEmpty();
  await expect(page.locator('#saveWorkflow')).toBeEnabled();
  await page.locator('#saveWorkflow').click();
  await expect(page.locator('#planSaved')).toContainText('Saved draft v1');
  await page.locator('#versionsTab').click();
  await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
  await expect(page.locator('#workflowMinimum')).toHaveValue('2');
  await expect(props.getByLabel('Required signatures')).toHaveValue('2');
});
