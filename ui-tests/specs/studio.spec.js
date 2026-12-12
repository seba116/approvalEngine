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

test('studio captures complex sequence parallel alternative workflow',async({page,request})=>{
  await page.goto('/');
  await page.locator('#groupName').fill('StudioDemoSigners');
  await page.locator('#members').fill('TreasuryDemo, RiskDemo, ComplianceDemo, LegalDemo, LegalBackupDemo, DirectorDemo, ExecutiveDemo');
  await page.locator('#saveGroup').click();
  await expect(page.locator('#groups')).toContainText('TreasuryDemo');
  const response=await request.post('/api/rules',{data:{
    code:'PAYMENT_VALIDATION',schemaVersion:1,actor:'studio-maker',
    policy:{name:'Complex payment workflow',priority:0,
      criteria:[{key:'amount',op:'BETWEEN',values:[500000,1000000]}],
      expression:{type:'AND',children:[
        {type:'USER',target:'TreasuryDemo'},
        {type:'AND',children:[{type:'USER',target:'RiskDemo'},{type:'USER',target:'ComplianceDemo'}]},
        {type:'OR',children:[{type:'USER',target:'LegalDemo'},{type:'USER',target:'LegalBackupDemo'}]},
        {type:'OR',children:[{type:'N_OF',target:'CEO',n:2},{type:'AND',children:[{type:'USER',target:'DirectorDemo'},{type:'USER',target:'ExecutiveDemo'}]}]}
      ]}}
  }});
  expect(response.ok(),await response.text()).toBeTruthy();
  const draft=await response.json();
  await page.setViewportSize({width:1920,height:1200});
  await page.goto('/studio.html');
  await page.locator('#workflowDraft').selectOption(draft.id+'/'+draft.version);
  const canvas=page.locator('#workflowTree'), props=page.locator('#studioProperties'), palette=page.locator('#studioPalette');
  const selectNode=async(id)=>canvas.getByRole('button',{name:new RegExp(' · '+id+'$')}).click();
  const add=async(parent,kind)=>{await selectNode(parent);await palette.getByRole('button',{name:new RegExp('^'+kind)}).click();};
  const leaf=async(parent,path)=>{await add(parent,'Approval');await props.locator('select').nth(1).selectOption(path);};
  await props.locator('select').first().selectOption('Sequence');
  await leaf('root','0');
  await add('root','Parallel');
  await leaf('step-2','1');
  await leaf('step-2','2');
  await add('root','Alternative');
  await leaf('step-5','3/0');
  await leaf('step-5','3/1');
  await selectNode('root');
  await expect(canvas.locator('[data-kind="Approval"]')).toHaveCount(5);
  await expect(canvas.locator('[data-kind="Parallel"]')).toHaveCount(1);
  await expect(canvas.locator('[data-kind="Alternative"]')).toHaveCount(1);
  await expect(canvas).toContainText('2 OF CEO');
  await page.screenshot({path:test.info().outputPath('studio-complex-workflow.png'),fullPage:true});
});
