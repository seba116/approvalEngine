const { test, expect } = require('@playwright/test');

test('persistent ordered workflow rejects early signatures and survives reload', async ({ page, request }) => {
  const draft = await request.post('/api/rules', {data:{
    code:'PAYMENT_VALIDATION', schemaVersion:1, actor:'maker',
    policy:{name:'Browser ordered workflow',priority:1000,
      criteria:[{key:'amount',op:'BETWEEN',values:[0,100000]}],
      expression:{type:'AND',children:[{type:'USER',target:'Alice'},{type:'USER',target:'Bob'}]}}
  }});
  expect(draft.ok()).toBeTruthy();
  const rule=await draft.json();
  await page.goto('/index.html');
  await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
  await page.locator('#workflowTree select').first().selectOption('Sequence');
  await page.getByRole('button',{name:'Add workflow step',exact:true}).click();
  const controls=page.locator('#workflowTree select');
  await controls.nth(2).selectOption('0');
  await controls.nth(4).selectOption('1');
  const attached=page.waitForResponse(r=>r.url().includes('/api/approval-requests/workflows/')&&r.request().method()==='POST');
  await page.locator('#saveWorkflow').click();
  expect((await attached).status()).toBe(204);
  const published=await request.post('/api/rules/'+rule.id+'/'+rule.version+'/publish',{data:{name:'checker'}});
  expect(published.ok()).toBeTruthy();
  await page.locator('#type').selectOption({label:'PAYMENT_VALIDATION v1'});
  await page.locator('#context [data-key="amount"]').fill('100');
  await page.locator('#context [data-key="currency"]').selectOption('EUR');
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  const id=await page.locator('#requestId').inputValue();
  await page.locator('#requestActor').fill('Bob');
  const early=page.locator('#requestStep option').nth(2);
  await expect(early).toHaveAttribute('disabled','');
  const rejected=await request.post('/api/approval-requests/'+id+'/commands',{data:{
    commandId:require('node:crypto').randomUUID(),expectedVersion:1,action:'sign',actor:'Bob',stepId:await early.getAttribute('value')
  }});
  expect(rejected.status()).toBe(400);
  await page.locator('#requestActor').fill('Alice');
  await page.locator('#requestStep').selectOption({index:1});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await page.reload();
  await page.locator('#requestId').fill(id);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await page.locator('#requestActor').fill('Bob');
  await page.locator('#requestStep').selectOption({index:2});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await expect(page.locator('#requestHistory')).toContainText('Alice');
  await expect(page.locator('#requestHistory')).toContainText('Bob');
});
