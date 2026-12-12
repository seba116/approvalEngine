const {test,expect}=require('@playwright/test');
test('studio navigation preserves access to classic interface',async({page})=>{
  await page.goto('/studio.html');
  await expect(page.locator('#studioTitle')).toHaveText('Workflow builder');
  await expect(page.locator('#studioProperties')).toBeVisible();
  await page.getByRole('button',{name:'Approval requests',exact:true}).click();
  await expect(page.locator('#startRequest')).toBeVisible();
  await page.getByRole('button',{name:'Policies',exact:true}).click();
  await expect(page.locator('#saveRule')).toBeVisible();
  await page.getByRole('link',{name:'Classic interface'}).click();
  await expect(page.getByRole('heading',{name:'Generic Approval Engine',exact:true})).toBeVisible();
});

test('studio renders nested combination rules inside approval steps',async({page,request})=>{
  const response=await request.post('/api/rules',{data:{
    code:'PAYMENT_VALIDATION',schemaVersion:1,actor:'studio-maker',
    policy:{name:'Studio combination example',priority:0,
      criteria:[{key:'amount',op:'BETWEEN',values:[0,100000]}],
      expression:{type:'OR',children:[
        {type:'N_OF',target:'CEO',n:2},
        {type:'AND',children:[{type:'USER',target:'Alice'},{type:'USER',target:'Bob'}]}
      ]}}
  }});
  expect(response.ok()).toBeTruthy();
  const draft=await response.json();
  await page.goto('/studio.html');
  await page.locator('#workflowDraft').selectOption(draft.id+'/'+draft.version);
  const canvas=page.locator('#workflowTree');
  await expect(canvas.locator('.combination')).toBeVisible();
  await expect(canvas.locator('.signature-operator')).toHaveText(['OR','AND']);
  await expect(canvas).toContainText('2 OF CEO');
  await expect(canvas).toContainText('Alice');
  await expect(canvas).toContainText('Bob');
  await page.locator('#studioProperties select').first().selectOption('Sequence');
  await page.getByRole('button',{name:'Add approval step',exact:true}).click();
  await expect(canvas.locator('.workflow-block')).toHaveCount(2);
  await expect(canvas.locator('.combination')).toBeVisible();
  await page.screenshot({path:test.info().outputPath('studio-workflow.png'),fullPage:true});
});
