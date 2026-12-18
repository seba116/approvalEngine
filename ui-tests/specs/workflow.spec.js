const {pickSigner} = require('./simulator-helpers');
const { test, expect } = require('@playwright/test');
const { randomUUID } = require('node:crypto');

test('persistent ordered workflow rejects early signatures and survives reload', async ({ page, request }) => {
  // Isolate this payment flow from higher-priority rules published by other browser tests.
  const schemas = await request.get('/api/schemas');
  expect(schemas.ok()).toBeTruthy();
  const payment = (await schemas.json()).find(s=>s.code==='PAYMENT_VALIDATION' && s.version===1);
  expect(payment).toBeDefined();
  const code = 'ORDERED_'+randomUUID().replaceAll('-','');
  const registered = await request.post('/api/schemas',{data:{...payment,code}});
  expect(registered.ok()).toBeTruthy();
  const draft = await request.post('/api/rules', {data:{
    code, schemaVersion:1, actor:'maker',
    policy:{name:'Browser ordered workflow',priority:1000,
      criteria:[{key:'amount',op:'BETWEEN',values:[0,100000]}],
      expression:{type:'AND',children:[{type:'USER',target:'Alice'},{type:'USER',target:'Bob'}]}}
  }});
  expect(draft.ok()).toBeTruthy();
  const rule=await draft.json();
  const revision=rule.id+'/'+rule.version;
  const navigate=name=>page.locator('#studioNav').getByRole('button',{name,exact:true}).click();
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  await navigate('Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  const row=page.locator('#rules .policy-card').filter({hasText:'Browser ordered workflow'});
  await row.getByRole('button',{name:'Configure order',exact:true}).click();
  await expect(page.locator('#workflowDraft')).toHaveValue(revision);
  const props=page.locator('#studioProperties');
  await props.locator('select').first().selectOption('Sequence');
  for(const path of ['0','1']){
    await page.locator('#workflowTree').getByRole('button',{name:'Sequence · root',exact:true}).click();
    await props.getByRole('button',{name:'Add approval step'}).click();
    await props.locator('select').nth(1).selectOption(path);
  }
  await navigate('Simulator');
  await navigate('Approval Policies');
  await expect(page.locator('#workflowTree')).toBeVisible();
  await row.getByRole('button',{name:'Configure order',exact:true}).click();
  await expect(page.locator('#workflowTree [data-kind="Approval"]')).toHaveCount(2);
  const attached=page.waitForResponse(r=>r.url().endsWith('/api/approval-requests/workflows/'+revision)&&r.request().method()==='POST');
  await page.locator('#saveWorkflow').click();
  expect((await attached).status()).toBe(204);
  await expect(row.getByRole('button',{name:'Configure order'})).toHaveCount(0);
  const published=await request.post('/api/rules/'+revision+'/publish',{data:{name:'checker'}});
  expect(published.ok()).toBeTruthy();
  await navigate('Simulator');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#context [data-key="amount"]').fill('100');
  await page.locator('#context [data-key="currency"]').selectOption('EUR');
  await page.locator('#savedRequests').click();
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toHaveText('Pending · version 1');
  const id=await page.locator('#requestId').inputValue();
  const endpoint='/api/approval-requests/'+id;
  const prefix=revision.replaceAll('-','')+'/';
  const first=prefix+'step-1', second=prefix+'step-2';
  await pickSigner(page,'Bob');
  const early=page.locator('#requestStep option').filter({hasText:'Bob'});
  await expect(early).toHaveAttribute('value',second);
  await expect(early).toHaveAttribute('disabled','');
  const rejected=await request.post(endpoint+'/commands',{data:{
    commandId:randomUUID(),expectedVersion:1,action:'sign',actor:'Bob',stepId:second
  }});
  expect(rejected.status()).toBe(400);
  const unchanged=await request.get(endpoint);
  expect(unchanged.ok()).toBeTruthy();
  const view=await unchanged.json();
  expect(view.snapshot.rules.map(r=>r.id+'/'+r.version)).toEqual([revision]);
  expect(view).toMatchObject({status:'Pending',version:1,activeStepIds:[first]});
  expect(view.events.map(e=>e.action)).toEqual(['start']);
  await pickSigner(page,'Alice');
  await page.locator('#requestStep').selectOption(first);
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toHaveText('InProgress · version 2');
  await page.reload();
  await navigate('Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toHaveText('InProgress · version 2');
  await expect(page.locator('#requestStep')).toHaveValue(second);
  await pickSigner(page,'Bob');
  await page.locator('#requestStep').selectOption(second);
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toHaveText('Approved · version 3');
  await expect(page.locator('#requestHistory')).toContainText('Alice');
  await expect(page.locator('#requestHistory')).toContainText('Bob');
  await navigate('Approval Policies');
  await row.getByRole('button',{name:'Load as new version'}).click();
  await expect(page.locator('#attachmentNotice')).toBeVisible();
  await page.locator('#designerNewRule').click();
  await expect(page.locator('#attachmentNotice')).toBeHidden();
});
