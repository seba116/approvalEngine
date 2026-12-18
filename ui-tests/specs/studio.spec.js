const {pickSigner, pickSigners} = require('./simulator-helpers');
const {test,expect}=require('@playwright/test');
async function navigate(page,name){
  await page.getByRole('button',{name,exact:true}).click();
}
async function publishDraft(page,version,name){
  const card=page.locator(`#rules .policy-card[data-status="Draft"][data-version="${version}"]`).filter({hasText:name});
  const toggle=card.locator('.policy-toggle');
  if(await toggle.getAttribute('aria-expanded')==='false') await toggle.click();
  await card.getByRole('button',{name:'Publish',exact:true}).click();
}
async function legacyWorkflow(page){
  const url=new URL(page.url());
  if(!url.searchParams.has('legacy')){url.searchParams.set('legacy','1');await page.evaluate(href=>history.replaceState(null,'',href),url.href);}
  await navigate(page,'Approval Policies');
  await page.locator('#versionsTab').click();
  await page.locator('#legacyWorkflowDetails').evaluate(e=>e.open=true);
}
test('unified navigation exposes configuration and testing without classic link',async({page})=>{
  await page.goto('/studio.html');
  await expect(page.locator('#studioTitle')).toHaveText('Schemas');
  await expect(page.locator('#schemaFields')).toBeVisible();
  await navigate(page,'Approval Policies');
  await expect(page.locator('#legacyWorkflowDetails')).toBeHidden();
  await expect(page.locator('#versionsTab')).toHaveAttribute('aria-selected','true');
  await expect(page.locator('#saveRule')).toBeHidden();
  await page.locator('#designerTab').click();
  await expect(page.locator('#saveRule')).toBeVisible();
  for(const [name,selector] of [['Simulator','#startSimulation'],['Test Cases','#saveTest'],['Regression Tests','#runAllTests'],['Test Results','#workflowRunHistory'],['Groups & signers','#saveGroup']]){
    await navigate(page,name);
    await expect(page.locator(selector)).toBeVisible();
  }
  await expect(page.locator('#studioNav button')).toHaveCount(7);
  await expect(page.getByRole('link',{name:'Classic interface'})).toHaveCount(0);
});

test('Classic bookmarks redirect to Studio and preserve the attachment option',async({page})=>{
  const response = await page.goto('/index.html?legacy=1');
  expect(response.status()).toBe(200);
  expect((await response.request().redirectedFrom().response()).status()).toBe(308);
  await expect(page).toHaveURL(/\/studio\.html\?legacy=1$/);
  await expect(page.locator('#message')).toHaveText('OK');
  await navigate(page,'Approval Policies');
  await expect(page.locator('#legacyWorkflowDetails > summary')).toBeVisible();
  await page.locator('#designerTab').click();
  await expect(page.locator('#simplePolicyPanel')).toBeVisible();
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
  await legacyWorkflow(page);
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
  await page.goto('/studio.html');
  await navigate(page,'Groups & signers');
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
  await legacyWorkflow(page);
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

test('studio execution captures ordered progress', async ({ page, request }) => {
  const draft = await request.post('/api/rules', {data:{
    code:'PAYMENT_VALIDATION', schemaVersion:1, actor:'maker',
    policy:{name:'Studio execution workflow',priority:1001,
      criteria:[{key:'amount',op:'BETWEEN',values:[0,100000]}],
      expression:{type:'AND',children:[{type:'USER',target:'Alice'},{type:'USER',target:'Bob'}]}}
  }});
  expect(draft.ok()).toBeTruthy();
  const rule=await draft.json();
  await page.goto('/studio.html');
  await legacyWorkflow(page);
  await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
  const props=page.locator('#studioProperties');
  await props.locator('select').first().selectOption('Sequence');
  await page.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.locator('select').nth(1).selectOption('0');
  await page.locator('#workflowTree').getByRole('button',{name:/ · root$/}).click();
  await page.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.locator('select').nth(1).selectOption('1');
  const attached=page.waitForResponse(r=>r.url().includes('/api/approval-requests/workflows/')&&r.request().method()==='POST');
  await page.locator('#saveWorkflow').click();
  expect((await attached).status()).toBe(204);
  const published=await request.post('/api/rules/'+rule.id+'/'+rule.version+'/publish',{data:{name:'checker'}});
  expect(published.ok()).toBeTruthy();
  await page.getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#type').selectOption({label:'PAYMENT_VALIDATION v1'});
  await page.locator('#context [data-key="amount"]').fill('100');
  await page.locator('#context [data-key="currency"]').selectOption('EUR');
  await page.locator('#savedRequests').click();
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  const id=await page.locator('#requestId').inputValue();
  await pickSigner(page,'Bob');
  const early=page.locator('#requestStep option').nth(2);
  await expect(early).toHaveAttribute('disabled','');
  const rejected=await request.post('/api/approval-requests/'+id+'/commands',{data:{
    commandId:require('node:crypto').randomUUID(),expectedVersion:1,action:'sign',actor:'Bob',stepId:await early.getAttribute('value')
  }});
  expect(rejected.status()).toBe(400);
  await pickSigner(page,'Alice');
  await page.locator('#requestStep').selectOption({index:1});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await page.setViewportSize({width:1920,height:1200});
  await page.screenshot({path:test.info().outputPath('studio-execution-progress.png'),fullPage:true});
  await page.reload();
  await page.getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await expect(page.locator('#type option:checked')).toHaveText('PAYMENT_VALIDATION v1');
  await expect(page.locator('#context [data-key="amount"]')).toHaveValue('100');
  await expect(page.locator('#context [data-key="currency"]')).toHaveValue('EUR');
  await pickSigner(page,'Bob');
  await page.locator('#requestStep').selectOption({index:2});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await expect(page.locator('#requestHistory')).toContainText('Alice');
  await expect(page.locator('#requestHistory')).toContainText('Bob');
  await page.screenshot({path:test.info().outputPath('studio-execution-approved.png'),fullPage:true});
});


test('studio administration registers schema versions and restores typed fields', async ({page,request})=>{
  const code='STUDIO_SCHEMA_'+require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12).toUpperCase();
  const field={key:'category',label:'Category',kind:'string',operators:['EQ','IN'],options:['A','B'],requiredInContext:true,requiredInRule:false};
  const schema={code,version:1,fields:[field]};
  await page.goto('/studio.html');
  await navigate(page,'Schemas');
  await page.locator('#newSchema').click();
  await page.locator('details:has(#schema)').evaluate(details=>{details.open=true;});
  await expect(page.locator('#schema')).toBeVisible();
  await page.locator('#schema').fill('{invalid json');
  await page.locator('#saveSchema').click();
  await expect(page.locator('#message')).not.toHaveText('OK');
  await expect(page.locator('#message')).not.toBeEmpty();
  for(const version of [1,2]){
    await page.locator('#schema').fill(JSON.stringify({...schema,version,fields:version===1?[field]:[{...field,options:['A','B','C']}]},null,2));
    const saved=page.waitForResponse(r=>r.url().endsWith('/api/schemas')&&r.request().method()==='POST');
    await page.locator('#saveSchema').click();
    expect((await saved).ok()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
  }
  const response=await request.get('/api/schemas');
  expect(response.ok()).toBeTruthy();
  const versions=(await response.json()).filter(s=>s.code===code);
  expect(versions.map(s=>s.version).sort()).toEqual([1,2]);
  await page.screenshot({path:test.info().outputPath('studio-schema-administration.png'),fullPage:true});
  await page.reload();
  await page.getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#type').selectOption({label:code+' v1'});
  await expect(page.locator('#context [data-key="category"] option')).toHaveText(['A','B']);
  await page.locator('#type').selectOption({label:code+' v2'});
  await expect(page.locator('#context [data-key="category"] option')).toHaveText(['A','B','C']);
  await expect(page.locator('#context [data-key="category"]')).toHaveAttribute('required','');
});


test('studio administration persists isolated overlapping signer groups and membership updates', async ({page,request})=>{
  const suffix=require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12);
  const treasury='Treasury_'+suffix, risk='Risk_'+suffix;
  const alice='Alice_'+suffix, bob='Bob_'+suffix, carol='Carol_'+suffix;
  await page.goto('/studio.html');
  await page.getByRole('button',{name:'Groups & signers',exact:true}).click();
  const readGroups=async()=>{
    const response=await request.get('/api/groups');
    expect(response.ok()).toBeTruthy();
    return response.json();
  };
  const assertMembers=async(group,members)=>{
    await expect.poll(async()=> (await readGroups())[group]?.slice().sort()).toEqual([...members].sort());
    await expect.poll(async()=>JSON.parse(await page.locator('#groups').textContent())[group]?.slice().sort()).toEqual([...members].sort());
  };
  const save=async(group,input)=>{
    await page.locator('#groupName').fill(group);
    await page.locator('#members').fill(input);
    const saved=page.waitForResponse(r=>r.url().endsWith('/api/groups/'+encodeURIComponent(group))&&r.request().method()==='PUT');
    await page.locator('#saveGroup').click();
    expect((await saved).ok()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
  };
  const beforeInvalid=await readGroups();
  await page.locator('#groupName').fill('   ');
  await page.locator('#members').fill(alice);
  await page.locator('#saveGroup').click();
  await expect(page.locator('#message')).toHaveText('Group ID is required.');
  expect(await readGroups()).toEqual(beforeInvalid);
  await page.screenshot({path:test.info().outputPath('studio-group-validation.png'),fullPage:true});
  await save(treasury,'  '+alice+' , , '+bob+'  ');
  await assertMembers(treasury,[alice,bob]);
  await save(risk,bob+', '+carol);
  await assertMembers(risk,[bob,carol]);
  await assertMembers(treasury,[alice,bob]);
  await save(treasury,alice+', '+carol+', '+alice);
  await assertMembers(treasury,[alice,carol]);
  await assertMembers(risk,[bob,carol]);
  await page.reload();
  await page.getByRole('button',{name:'Groups & signers',exact:true}).click();
  await assertMembers(treasury,[alice,carol]);
  await assertMembers(risk,[bob,carol]);
  await page.screenshot({path:test.info().outputPath('studio-group-administration.png'),fullPage:true});
});


// Batch acceptance: each scenario provisions its own schema, group and policy via Studio.
async function campaignSetup(page,request,kind='USER',publish=true){
  const key=require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12);
  const code='CAMPAIGN_'+key.toUpperCase(), group='Group_'+key, alice='Alice_'+key,bob='Bob_'+key;
  const nav=async name=>page.getByRole('button',{name,exact:true}).click();
  const submit=async(selector,endpoint,method='POST')=>{
    const pending=page.waitForResponse(r=>r.url().includes(endpoint)&&r.request().method()===method);
    await page.locator(selector).click();
    const response=await pending;
    expect(response.ok(),await response.text()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
    return response;
  };
  await page.goto('/studio.html');
  await nav('Schemas');
  await page.locator('details:has(#schema)').evaluate(details=>{details.open=true;});
  await expect(page.locator('#schema')).toBeVisible();
  await page.locator('#schema').fill(JSON.stringify({code,version:1,fields:[{key:'category',label:'Category',kind:'string',operators:['EQ','IN'],options:['A','B'],requiredInContext:true,requiredInRule:false}]}));
  await submit('#saveSchema','/api/schemas');
  await nav('Groups & signers');
  await page.locator('#groupName').fill(group);
  await page.locator('#members').fill(alice+','+bob);
  await submit('#saveGroup','/api/groups/','PUT');
  await nav('Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#newRule').click();
  await page.locator('#name').fill('Policy '+key);
  await page.locator('#tree select').first().selectOption(kind);
  await page.locator('#tree select').nth(1).selectOption(kind==='USER'?alice:group);
  if(kind==='N_OF') await page.locator('#tree input[type=number]').fill('2');
  const rule=await (await submit('#saveRule','/api/rules')).json();
  await page.locator('#versionsTab').click();
  if(publish){
    const pending=page.waitForResponse(r=>r.url().includes('/publish')&&r.request().method()==='POST');
    await publishDraft(page,rule.version,'Policy '+key);
    expect((await pending).ok()).toBeTruthy();
    await expect(page.locator('#rules')).toContainText('Published');
  }
  const context=async()=>page.locator('#context [data-key="category"]').selectOption('A');
  const start=async()=>{
    await nav('Simulator');await context();
    await page.locator('#savedRequests').click();
    await page.locator('#requestResource').fill(key);
    await page.locator('#requestActor').fill(alice);
    await submit('#startRequest','/api/approval-requests');
    return page.locator('#requestId').inputValue();
  };
  const sign=async(actor,action='sign')=>{
    await pickSigner(page,actor);
    await page.locator('#requestAction').selectOption(action);
    const pending=page.waitForResponse(r=>r.url().endsWith('/commands')&&r.request().method()==='POST');
    await page.locator('#applyRequest').click();return pending;
  };
  return {key,code,group,alice,bob,rule,nav,context,start,sign,submit};
}

test('POL-01 UI policy creation publication and reload',async({page,request})=>{
  const c=await campaignSetup(page,request);
  await page.reload();await c.nav('Approval Policies');
  await page.locator('#type').selectOption({label:c.code+' v1'});
  await expect(page.locator('#rules')).toContainText('Policy '+c.key);
  await expect(page.locator('#rules')).toContainText('Published');
  await page.screenshot({path:test.info().outputPath('POL-01.png'),fullPage:true});
});

for(const kind of ['USER','N_OF','ALL_OF']){
  test('EXE approval execution '+kind,async({page,request})=>{
    const c=await campaignSetup(page,request,kind);
    await c.start();
    expect((await c.sign(c.alice)).ok()).toBeTruthy();
    if(kind!=='USER'){
      await expect(page.locator('#requestStatus')).toContainText('InProgress');
      expect((await c.sign(c.bob)).ok()).toBeTruthy();
    }
    await expect(page.locator('#requestStatus')).toContainText('Approved');
    await page.screenshot({path:test.info().outputPath('EXE-'+kind+'.png'),fullPage:true});
  });
}

test('SIG-01 unauthorized signer cannot approve',async({page,request})=>{
  const c=await campaignSetup(page,request);await c.start();
  const signer=page.getByRole('combobox',{name:'Signer',exact:true});
  await signer.fill('Unknown_'+c.key);
  await expect(page.getByText('No matching signers',{exact:true})).toBeVisible();
  expect((await c.sign(c.bob)).ok()).toBeFalsy();
  await expect(page.locator('#requestStatus')).not.toContainText('Approved');
  await expect(page.locator('#message')).not.toHaveText('OK');
});

test('SIG-02 repeated signer cannot satisfy two distinct signatures',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');await c.start();
  expect((await c.sign(c.alice)).ok()).toBeTruthy();
  await c.sign(c.alice);
  await expect(page.locator('#requestStatus')).not.toContainText('Approved');
  expect((await c.sign(c.bob)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
});

test('AUD-01 restore completed request context and actor history',async({page,request})=>{
  const c=await campaignSetup(page,request);const id=await c.start();
  expect((await c.sign(c.alice)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await page.reload();await c.nav('Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await expect(page.locator('#context [data-key="category"]')).toHaveValue('A');
  await expect(page.locator('#requestHistory')).toContainText(c.alice);
  await expect(page.locator('#requestResource')).toHaveValue(c.key);
});

test('UX-01 unknown request shows meaningful failure',async({page,request})=>{
  const c=await campaignSetup(page,request);await c.nav('Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(require('node:crypto').randomUUID());
  await page.locator('#loadRequest').click();
  await expect(page.locator('#message')).not.toHaveText('OK');
  await expect(page.locator('#message')).not.toBeEmpty();
  await page.screenshot({path:test.info().outputPath('UX-01.png'),fullPage:true});
});

test('REG-01 save and execute isolated regression suite through UI',async({page,request})=>{
  const c=await campaignSetup(page,request);await c.nav('Test Cases');await c.context();
  await pickSigners(page,c.alice);
  await page.locator('#testSuite').fill(c.key);
  await page.locator('#testName').fill('Approval '+c.key);
  await page.locator('#testExpected').selectOption('true');
  await c.submit('#saveTest','/api/test-cases');
  await c.nav('Regression Tests');
  await page.locator('#runSuite').click();
  await expect(page.locator('#message')).toHaveText('OK');
  await expect(page.locator('#testResults')).toContainText('1/1 passed');
  await expect(page.getByText('Approval '+c.key,{exact:false}).first()).toBeVisible();
  await page.screenshot({path:test.info().outputPath('REG-01.png'),fullPage:true});
});


test('POL-02 create a new policy version through Studio',async({page,request})=>{
  const c=await campaignSetup(page,request);
  await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
  await page.locator('#name').fill('Revised '+c.key);
  await page.locator('#priority').fill('20');
  const revised=await (await c.submit('#saveRule','/api/rules')).json();
  expect(revised.id).toBe(c.rule.id);
  expect(revised.version).toBe(c.rule.version+1);
  await page.locator('#versionsTab').click();
  await expect(page.locator('#rules')).toContainText('Revised '+c.key);
});

test('SIG-03 rejected request cannot subsequently be approved',async({page,request})=>{
  const c=await campaignSetup(page,request);const id=await c.start();
  expect((await c.sign(c.alice,'reject')).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Rejected');
  await expect(page.locator('#applyRequest')).toBeDisabled();
  const endpoint='/api/approval-requests/'+id;
  const before=await (await request.get(endpoint)).json();
  const attempted=await request.post(endpoint+'/commands',{data:{commandId:require('node:crypto').randomUUID(),expectedVersion:before.version,action:'sign',actor:c.alice,stepId:null}});
  expect(attempted.ok()).toBeFalsy();
  expect(await (await request.get(endpoint)).json()).toEqual(before);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Rejected');
  await page.screenshot({path:test.info().outputPath('SIG-03.png'),fullPage:true});
});

test('SIG-04 stale concurrent command cannot overwrite accepted signature',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');const id=await c.start();
  const endpoint='/api/approval-requests/'+id;
  const before=await (await request.get(endpoint)).json();
  const stepId=await page.locator('#requestStep').inputValue();
  const command=actor=>({commandId:require('node:crypto').randomUUID(),expectedVersion:before.version,action:'sign',actor,stepId:stepId||null});
  const responses=await Promise.all([request.post(endpoint+'/commands',{data:command(c.alice)}),request.post(endpoint+'/commands',{data:command(c.bob)})]);
  expect(responses.filter(r=>r.ok())).toHaveLength(1);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
});

test('AUD-02 in-progress threshold request survives reload',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');const id=await c.start();
  expect((await c.sign(c.alice)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await page.reload();await c.nav('Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await expect(page.locator('#requestHistory')).toContainText(c.alice);
  expect((await c.sign(c.bob)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
});

test('UX-02 request administration fits tablet viewport',async({page,request})=>{
  const c=await campaignSetup(page,request);await c.start();
  await page.setViewportSize({width:1024,height:768});
  await expect(page.locator('#requestStatus')).toBeVisible();
  await expect(page.locator('#applyRequest')).toBeVisible();
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(1024);
  await page.screenshot({path:test.info().outputPath('UX-02.png'),fullPage:true});
});


for(const kind of ['Sequence','Parallel','Alternative']){
  test('WF execution '+kind+' with independent UI configuration',async({page,request})=>{
    const c=await campaignSetup(page,request,'USER',false);
    await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
    await page.locator('#tree select').first().selectOption(kind==='Alternative'?'OR':'AND');
    await page.locator('#tree .node').nth(1).locator('select').first().selectOption('USER');
    await page.locator('#tree .node').nth(1).locator('select').nth(1).selectOption(c.alice);
    await page.locator('#tree > .node > button').filter({hasText:'Add child'}).click();
    await page.locator('#tree .node').nth(2).locator('select').first().selectOption('USER');
    await page.locator('#tree .node').nth(2).locator('select').nth(1).selectOption(c.bob);
    const rule=await (await c.submit('#saveRule','/api/rules')).json();
    await legacyWorkflow(page);
    await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
    const props=page.locator('#studioProperties'),canvas=page.locator('#workflowTree');
    await props.locator('select').first().selectOption(kind);
    for(const path of ['0','1']){
      await canvas.getByRole('button',{name:/ · root$/}).click();
      await page.getByRole('button',{name:'Add approval step',exact:true}).click();
      await props.locator('select').nth(1).selectOption(path);
    }
    const attached=page.waitForResponse(r=>r.url().includes('/api/approval-requests/workflows/')&&r.request().method()==='POST');
    await page.locator('#saveWorkflow').click();expect((await attached).ok()).toBeTruthy();
    await c.nav('Approval Policies');
    const published=page.waitForResponse(r=>r.url().includes('/publish')&&r.request().method()==='POST');
    await publishDraft(page,rule.version,'Policy '+c.key);
    expect((await published).ok()).toBeTruthy();
    await c.start();
    const steps=page.locator('#requestStep');
    await steps.selectOption({index:kind==='Parallel'?2:1});
    expect((await c.sign(kind==='Parallel'?c.bob:c.alice)).ok()).toBeTruthy();
    if(kind!=='Alternative'){
      await expect(page.locator('#requestStatus')).toContainText('InProgress');
      await steps.selectOption({index:kind==='Parallel'?1:2});
      expect((await c.sign(kind==='Parallel'?c.alice:c.bob)).ok()).toBeTruthy();
    }
    await expect(page.locator('#requestStatus')).toContainText('Approved');
    await page.screenshot({path:test.info().outputPath('WF-'+kind+'.png'),fullPage:true});
  });
}

test('SIG-05 replay identical command without extra signature',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');const id=await c.start();
  const endpoint='/api/approval-requests/'+id;
  const before=await (await request.get(endpoint)).json();
  const data={commandId:require('node:crypto').randomUUID(),expectedVersion:before.version,action:'sign',actor:c.alice,stepId:(await page.locator('#requestStep').inputValue())||null};
  expect((await request.post(endpoint+'/commands',{data})).ok()).toBeTruthy();
  const first=await (await request.get(endpoint)).json();
  await request.post(endpoint+'/commands',{data});
  const second=await (await request.get(endpoint)).json();
  expect(second).toEqual(first);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).not.toContainText('Approved');
});


async function combinedWorkflow(page,request,reuseSigner=false){
  const c=await campaignSetup(page,request,'USER',false);
  const carol='Carol_'+c.key,david='David_'+c.key,grace='Grace_'+c.key,emma='Emma_'+c.key,frank='Frank_'+c.key,risk='Risk_'+c.key;
  await c.nav('Groups & signers');
  for(const [group,members] of [[c.group,[c.alice,c.bob,carol]],[risk,[c.bob,david]],['Individuals_'+c.key,[grace,emma,frank]]]){
    await page.locator('#groupName').fill(group);await page.locator('#members').fill(members.join(','));
    await c.submit('#saveGroup','/api/groups/','PUT');
  }
  await c.nav('Approval Policies');
  await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
  const root=page.locator('#tree > .node');
  const node=path=>path.reduce((loc,i)=>loc.locator(':scope > .node').nth(i),root);
  const type=async(path,value)=>node(path).locator(':scope > select').first().selectOption(value);
  const target=async(path,value)=>node(path).locator(':scope > select').nth(1).selectOption(value);
  const add=async path=>node(path).locator(':scope > button').filter({hasText:'Add child'}).click();
  await type([],'AND');
  await type([0],'USER');await target([0],grace);
  await add([]);await type([1],'N_OF');await target([1],c.group);
  await node([1]).locator(':scope > input[type=number]').fill('2');
  await add([]);await type([2],'ALL_OF');await target([2],risk);
  await add([]);await type([3],'OR');
  await type([3,0],'USER');await target([3,0],emma);
  await add([3]);await type([3,1],'USER');await target([3,1],frank);
  const rule=await (await c.submit('#saveRule','/api/rules')).json();
  await legacyWorkflow(page);
  await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
  const canvas=page.locator('#workflowTree'),props=page.locator('#studioProperties'),palette=page.locator('#studioPalette');
  const select=async id=>canvas.getByRole('button',{name:new RegExp(' · '+id+'$')}).click();
  const append=async(parent,kind,path)=>{await select(parent);await palette.getByRole('button',{name:new RegExp('^'+kind)}).click();if(path!==undefined)await props.locator('select').nth(1).selectOption(path);};
  await props.locator('select').first().selectOption('Sequence');
  await append('root','Approval','0');
  await append('root','Parallel');
  await append('step-2','Approval','1');
  await append('step-2','Approval','2');
  await append('root','Alternative');
  await append('step-5','Approval','3/0');
  await append('step-5','Approval','3/1');
  await expect(canvas.locator('[data-kind="Approval"]')).toHaveCount(5);
  await page.screenshot({path:test.info().outputPath('WF-04-builder.png'),fullPage:true});
  const attached=page.waitForResponse(r=>r.url().includes('/api/approval-requests/workflows/')&&r.request().method()==='POST');
  await page.locator('#saveWorkflow').click();expect((await attached).ok()).toBeTruthy();
  await c.nav('Approval Policies');
  const published=page.waitForResponse(r=>r.url().includes('/publish')&&r.request().method()==='POST');
  await publishDraft(page,rule.version,'Policy '+c.key);
  expect((await published).ok()).toBeTruthy();
  const id=await c.start();
  const view=async()=>{const r=await request.get('/api/approval-requests/'+id);expect(r.ok()).toBeTruthy();return r.json();};
  const qualified=step=>rule.id.replace(/-/g,'')+'/'+rule.version+'/'+step;
  const active=async ids=>expect.poll(async()=>[...(await view()).activeStepIds].sort()).toEqual(ids.map(qualified).sort());
  const sign=async(step,actor)=>{await page.locator('#requestStep').selectOption(qualified(step));const response=await c.sign(actor);expect(response.ok(),step+' / '+actor+' HTTP '+response.status()+': '+await response.text()).toBeTruthy();const updated=await response.json();await expect(page.locator('#requestStatus')).toHaveText(updated.status+' · version '+updated.version);await expect(page.locator('#message')).toHaveText('OK');};
  await active(['step-1']);
  await sign('step-1',grace);
  await active(['step-3','step-4']);
  await sign('step-4',c.bob);
  await sign('step-4',david);
  await active(['step-3']);
  if(reuseSigner){
    const before=await view();
    await page.locator('#requestStep').selectOption(qualified('step-3'));
    const blocked=await c.sign(c.bob);
    expect(blocked.status()).toBe(409);
    expect(await blocked.text()).toContain('no feasible completion');
    await expect(page.locator('#message')).toContainText('Request refreshed');
    expect(await view()).toEqual(before);
    await active(['step-3']);
    await expect(page.locator('#requestStatus')).toContainText('InProgress');
    // Continue through the valid distinct allocation and verify final approval.
  }
  await sign('step-3',carol);
  await active(['step-3']);
  await page.screenshot({path:test.info().outputPath('WF-04-partial.png'),fullPage:true});
  await sign('step-3',c.alice);
  await active(['step-6','step-7']);
  await sign('step-7',frank);
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await active([]);
  const final=await view();
  expect(final.events.filter(e=>e.action==='sign').map(e=>[e.stepId,e.actor])).toEqual([['step-1',grace],['step-4',c.bob],['step-4',david],['step-3',carol],['step-3',c.alice],['step-7',frank]].map(([step,actor])=>[qualified(step),actor]));
  await page.reload();await c.nav('Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await expect(page.locator('#applyRequest')).toBeDisabled();
  await page.screenshot({path:test.info().outputPath('WF-04-completed.png'),fullPage:true});
}

test('WF-04 combined sequence parallel alternative with overlapping groups',async({page,request})=>{
  await combinedWorkflow(page,request);
});

test('SIG-08 overlapping signer cannot complete two cumulative requirements',async({page,request})=>{
  await combinedWorkflow(page,request,true);
});

test('SIG-06 delayed command locks request controls and prevents duplicate submission',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');const id=await c.start();
  let calls=0,release,entered;
  const gate=new Promise(resolve=>release=resolve), seen=new Promise(resolve=>entered=resolve);
  await page.route('**/api/approval-requests/'+id+'/commands',async route=>{
    calls++;entered();await gate;await route.continue();
  });
  await pickSigner(page,c.alice);
  await page.locator('#applyRequest').click();
  try{
    await seen;
    for(const selector of ['#applyRequest','#startRequest','#loadRequest'])await expect(page.locator(selector)).toBeDisabled();
    await page.locator('#applyRequest').evaluate(e=>e.onclick());
    expect(calls).toBe(1);
  }finally{release();}
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await expect(page.locator('#applyRequest')).toBeEnabled();
  expect(calls).toBe(1);
  await page.unroute('**/api/approval-requests/'+id+'/commands');
  expect((await c.sign(c.bob)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
});

test('SIG-07 stale Studio command refreshes state without automatic retry',async({page,request})=>{
  const c=await campaignSetup(page,request,'N_OF');const id=await c.start();
  const endpoint='/api/approval-requests/'+id;
  const before=await (await request.get(endpoint)).json();
  const stepId=await page.locator('#requestStep').inputValue();
  const first=await request.post(endpoint+'/commands',{data:{commandId:require('node:crypto').randomUUID(),expectedVersion:before.version,action:'sign',actor:c.alice,stepId:stepId||null}});
  expect(first.ok()).toBeTruthy();
  const updated=await first.json();
  const stale=await c.sign(c.bob);expect(stale.status()).toBe(409);
  await expect(page.locator('#message')).toContainText('Request refreshed. Review before retrying.');
  await expect(page.locator('#requestStatus')).toHaveText(updated.status+' · version '+updated.version);
  expect(await (await request.get(endpoint)).json()).toEqual(updated);
  expect((await c.sign(c.bob)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
});

test('AUD-03 real API process restart preserves ordered workflow and command idempotency',async({browser})=>{
  test.setTimeout(180000);
  const fs=require('node:fs/promises'),os=require('node:os'),path=require('node:path');
  const {spawn}=require('node:child_process'),{once}=require('node:events');
  const net=require('node:net');
  const directory=await fs.mkdtemp(path.join(os.tmpdir(),'approval-restart-'));
  const database=path.join(directory,'approval.db');
  let child,context,baseURL,logs='';
  const stop=async()=>{
    if(!child)return;
    const process=child;
    if(process.exitCode===null&&process.signalCode===null){
      const exited=once(process,'exit');
      process.kill('SIGKILL');
      await exited;
    }
    child=null;
  };
  const boot=async()=>{
    const server=net.createServer();
    await new Promise((resolve,reject)=>{server.once('error',reject);server.listen(0,'127.0.0.1',resolve);});
    const port=server.address().port;
    await new Promise((resolve,reject)=>server.close(error=>error?reject(error):resolve()));
    baseURL='http://127.0.0.1:'+port;
    logs='';
    child=spawn('dotnet',['bin/Release/net10.0/Approval.Api.dll','--urls',baseURL],{
      cwd:path.resolve(__dirname,'../../Approval.Api'),
      env:{...process.env,ASPNETCORE_URLS:baseURL,ASPNETCORE_ENVIRONMENT:'Development',Approval__Mode:'Demo',ConnectionStrings__Approval:'',ConnectionStrings__DemoApproval:'Data Source='+database},
      stdio:['ignore','pipe','pipe']
    });
    child.stdout.on('data',data=>{logs+=data;});
    child.stderr.on('data',data=>{logs+=data;});
    let spawnError,readiness='not checked';
    child.on('error',error=>{spawnError=error;});
    try{await expect.poll(async()=>{
      if(spawnError||child.exitCode!==null)throw Error(String(spawnError||child.exitCode)+' '+logs);
      try{
        const response=await fetch(baseURL+'/api/schemas',{signal:AbortSignal.timeout(3000)});
        readiness='HTTP '+response.status+' '+(await response.text()).slice(0,300);
        return response.ok;
      }catch(error){readiness=String(error)+' '+String(error.cause||'');return false;}
    },{timeout:45000,message:'API process must start: '+baseURL}).toBeTruthy();}catch(error){throw Error(String(error)+'\nLast readiness: '+readiness+'\nServer log tail:\n'+logs.slice(-12000));}
    context=await browser.newContext({baseURL});
    return context.newPage();
  };
  try{
    let page=await boot();
    const c=await campaignSetup(page,context.request,'USER',false);
    await page.locator('#rules').getByRole('button',{name:'Load as new version'}).click();
    await page.locator('#tree select').first().selectOption('AND');
    await page.locator('#tree .node').nth(1).locator('select').first().selectOption('USER');
    await page.locator('#tree .node').nth(1).locator('select').nth(1).selectOption(c.alice);
    await page.locator('#tree > .node > button').filter({hasText:'Add child'}).click();
    await page.locator('#tree .node').nth(2).locator('select').first().selectOption('USER');
    await page.locator('#tree .node').nth(2).locator('select').nth(1).selectOption(c.bob);
    const rule=await (await c.submit('#saveRule','/api/rules')).json();
    await legacyWorkflow(page);
    await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
    const props=page.locator('#studioProperties'),canvas=page.locator('#workflowTree');
    await props.locator('select').first().selectOption('Sequence');
    for(const expressionPath of ['0','1']){
      await canvas.getByRole('button',{name:/ · root$/}).click();
      await page.getByRole('button',{name:'Add approval step',exact:true}).click();
      await props.locator('select').nth(1).selectOption(expressionPath);
    }
    const attached=page.waitForResponse(r=>r.url().includes('/api/approval-requests/workflows/')&&r.request().method()==='POST');
    await page.locator('#saveWorkflow').click();expect((await attached).ok()).toBeTruthy();
    await c.nav('Approval Policies');
    const published=page.waitForResponse(r=>r.url().includes('/publish')&&r.request().method()==='POST');
    await publishDraft(page,rule.version,'Policy '+c.key);
    expect((await published).ok()).toBeTruthy();
    const id=await c.start(),endpoint='/api/approval-requests/'+id;
    const initial=await (await context.request.get(endpoint)).json();
    expect(initial.activeStepIds).toHaveLength(1);
    const command={commandId:require('node:crypto').randomUUID(),expectedVersion:initial.version,action:'sign',actor:c.alice,stepId:initial.activeStepIds[0]};
    expect((await context.request.post(endpoint+'/commands',{data:command})).ok()).toBeTruthy();
    const before=await (await context.request.get(endpoint)).json();
    expect(before.status).toBe('InProgress');
    expect(before.activeStepIds).toHaveLength(1);
    expect(before.activeStepIds[0]).not.toBe(command.stepId);
    await context.close();context=null;
    await stop();
    expect((await fs.stat(database)).size).toBeGreaterThan(0);
    page=await boot();
    const recovered=await context.request.get(endpoint);
    expect(recovered.ok()).toBeTruthy();
    expect(await recovered.json()).toEqual(before);
    const replay=await context.request.post(endpoint+'/commands',{data:command});
    expect(replay.ok()).toBeTruthy();
    expect(await (await context.request.get(endpoint)).json()).toEqual(before);
    await page.goto('/studio.html');
    await page.getByRole('button',{name:'Simulator',exact:true}).click();
    await page.locator('#savedRequests').click();
    await page.locator('#requestId').fill(id);
    await page.locator('#loadRequest').click();
    await expect(page.locator('#requestStatus')).toHaveText(before.status+' · version '+before.version);
    await expect(page.locator('#context [data-key="category"]')).toHaveValue('A');
    await expect(page.locator('#requestResource')).toHaveValue(c.key);
    await expect(page.locator('#requestHistory')).toContainText(c.alice);
    await page.screenshot({path:test.info().outputPath('AUD-03-recovered.png'),fullPage:true});
    await page.locator('#requestStep').selectOption(before.activeStepIds[0]);
    await pickSigner(page,c.bob);
    await page.locator('#applyRequest').click();
    await expect(page.locator('#requestStatus')).toContainText('Approved');
    const final=await (await context.request.get(endpoint)).json();
    expect(final.version).toBe(before.version+1);
    expect(final.activeStepIds).toEqual([]);
    expect(final.events.filter(e=>e.action==='sign').map(e=>e.actor)).toEqual([c.alice,c.bob]);
    await page.screenshot({path:test.info().outputPath('AUD-03-completed.png'),fullPage:true});
  }finally{
    try{if(context)await context.close();}finally{await stop();await fs.rm(directory,{recursive:true,force:true});}
    await test.info().attach('restart-server-log',{body:logs,contentType:'text/plain'});
  }
});


async function selectionPolicy(page,c,name,priority,category,actor,publish=true){
  await c.nav('Approval Policies');
  await page.locator('#newRule').click();
  await page.locator('#name').fill(name);
  await page.locator('#priority').fill(String(priority));
  await page.locator('#addCriterion').click();
  await page.locator('#criteria select').nth(2).selectOption(category);
  await page.locator('#tree select').first().selectOption('USER');
  await page.locator('#tree select').nth(1).selectOption(actor);
  const rule=await (await c.submit('#saveRule','/api/rules')).json();
  await legacyWorkflow(page);
  await page.locator('#workflowDraft').selectOption(rule.id+'/'+rule.version);
  await page.locator('#studioProperties select').first().selectOption('Approval');
  await c.submit('#saveWorkflow','/api/approval-requests/workflows/');
  if(publish){
    await c.nav('Approval Policies');
    const pending=page.waitForResponse(r=>r.url().includes('/'+rule.id+'/'+rule.version+'/publish')&&r.request().method()==='POST');
    await publishDraft(page,rule.version,name);
    expect((await pending).ok()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
  }
  return rule;
}

for(const scenario of ['priority','tie','unmatched']){
  test('POL selection '+scenario+' resolves published matching workflows',async({page,request})=>{
    const c=await campaignSetup(page,request,'USER',false);
    const first=await selectionPolicy(page,c,'First '+c.key,100,'A',c.alice);
    const second=await selectionPolicy(page,c,'Second '+c.key,scenario==='tie'?100:50,'A',c.bob);
    await selectionPolicy(page,c,'Nonmatching '+c.key,200,'B',c.bob,scenario!=='unmatched');
    await selectionPolicy(page,c,'Draft '+c.key,300,'A',c.bob,false);
    await c.nav('Simulator');
    await page.locator('#context [data-key="category"]').selectOption(scenario==='unmatched'?'B':'A');
    await page.locator('#savedRequests').click();
    await page.locator('#requestResource').fill(c.key);
    await page.locator('#requestActor').fill(c.alice);
    if(scenario==='unmatched'){
      const pending=page.waitForResponse(r=>r.url().endsWith('/api/approval-requests')&&r.request().method()==='POST');
      await page.locator('#startRequest').click();
      const response=await pending;
      expect(response.ok()).toBeFalsy();
      expect(await response.text()).toContain('No matching policy');
      await expect(page.locator('#message')).toContainText('No matching policy');
      await expect(page.locator('#requestId')).toHaveValue('');
      return;
    }
    const view=await (await c.submit('#startRequest','/api/approval-requests')).json();
    const expected=scenario==='tie'?[first,second]:[first];
    expect(view.snapshot.rules.map(r=>r.id+'/'+r.version).sort()).toEqual(expected.map(r=>r.id+'/'+r.version).sort());
    const steps=expected.map(r=>r.id.replace(/-/g,'')+'/'+r.version+'/root');
    expect(view.activeStepIds.slice().sort()).toEqual(steps.slice().sort());
    expect(view.workflows.map(w=>w.id).sort()).toEqual(steps.slice().sort());
    await page.locator('#requestStep').selectOption(steps[steps.length-1]);
    expect((await c.sign(scenario==='tie'?c.bob:c.alice)).ok()).toBeTruthy();
    await expect(page.locator('#requestStatus')).toContainText('Approved');
    await page.screenshot({path:test.info().outputPath('POL-'+scenario+'.png'),fullPage:true});
  });
}


test('VER-01 schema versions isolate published policies and workflow priorities',async({page,request})=>{
  const c=await campaignSetup(page,request,'USER',false);
  const first=await selectionPolicy(page,c,'Schema one '+c.key,100,'A',c.alice);
  await c.nav('Schemas');
  await page.locator('details:has(#schema)').evaluate(details=>{details.open=true;});
  await expect(page.locator('#schema')).toBeVisible();
  await page.locator('#schema').fill(JSON.stringify({code:c.code,version:2,fields:[{key:'category',label:'Category',kind:'string',operators:['EQ','IN'],options:['A','B'],requiredInContext:true,requiredInRule:false}]}));
  await c.submit('#saveSchema','/api/schemas');
  await c.nav('Approval Policies');
  await page.locator('#type').selectOption({label:c.code+' v2'});
  const second=await selectionPolicy(page,c,'Schema two '+c.key,200,'A',c.bob);
  for(const [version,rule,actor] of [[1,first,c.alice],[2,second,c.bob]]){
    await c.nav('Simulator');
    await page.locator('#type').selectOption({label:c.code+' v'+version});
    await c.context();
    await page.locator('#savedRequests').click();
    await page.locator('#requestResource').fill(c.key+'-'+version);
    await page.locator('#requestActor').fill(actor);
    const view=await (await c.submit('#startRequest','/api/approval-requests')).json();
    expect(view.snapshot.schemaVersion).toBe(version);
    expect(view.snapshot.rules.map(r=>r.id)).toEqual([rule.id]);
    expect(view.activeStepIds).toEqual([rule.id.replace(/-/g,'')+'/'+rule.version+'/root']);
    expect((await c.sign(actor)).ok()).toBeTruthy();
    await expect(page.locator('#requestStatus')).toContainText('Approved');
  }
  await page.screenshot({path:test.info().outputPath('VER-01.png'),fullPage:true});
});

test('VER-02 publishing a revised policy preserves existing request workflow',async({page,request})=>{
  const c=await campaignSetup(page,request,'USER',false);
  const original=await selectionPolicy(page,c,'Versioned '+c.key,100,'A',c.alice);
  const oldId=await c.start();
  const endpoint='/api/approval-requests/'+oldId;
  const before=await (await request.get(endpoint)).json();
  await c.nav('Approval Policies');
  await page.locator('#rules .policy-card[data-status="Published"][data-version="1"]').filter({hasText:'Versioned '+c.key})
    .getByRole('button',{name:'Load as new version'}).click();
  await page.locator('#tree select').nth(1).selectOption(c.bob);
  const revised=await (await c.submit('#saveRule','/api/rules')).json();
  expect(revised.id).toBe(original.id);
  expect(revised.version).toBe(original.version+1);
  await legacyWorkflow(page);
  await page.locator('#workflowDraft').selectOption(revised.id+'/'+revised.version);
  await page.locator('#studioProperties select').first().selectOption('Approval');
  await c.submit('#saveWorkflow','/api/approval-requests/workflows/');
  await c.nav('Approval Policies');
  const pending=page.waitForResponse(r=>r.url().includes('/'+revised.id+'/'+revised.version+'/publish')&&r.request().method()==='POST');
  await publishDraft(page,revised.version,'Versioned '+c.key);
  expect((await pending).ok()).toBeTruthy();
  await expect(page.locator('#message')).toHaveText('OK');
  expect(await (await request.get(endpoint)).json()).toEqual(before);
  await c.nav('Simulator');
  await c.context();
  await page.locator('#requestResource').fill(c.key+'-new');
  await page.locator('#requestActor').fill(c.bob);
  const fresh=await (await c.submit('#startRequest','/api/approval-requests')).json();
  expect(fresh.snapshot.rules.map(r=>r.version)).toEqual([revised.version]);
  expect((await c.sign(c.bob)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await page.locator('#requestId').fill(oldId);
  await page.locator('#loadRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  expect((await c.sign(c.alice)).ok()).toBeTruthy();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
  await page.screenshot({path:test.info().outputPath('VER-02.png'),fullPage:true});
});


test('REG-WF-01 catalogue replays independent workflow twice',async({page,request})=>{
  await page.goto('/studio.html');
  await page.getByRole('button',{name:'Regression Tests',exact:true}).click();
  const host=page.locator('#workflowCaseResults');
  const ids=[];
  for(let i=0;i<2;i++){
    page.once('dialog',d=>d.accept());
    await page.locator('#workflowCases > div').filter({hasText:'REG-WF-01'}).getByRole('button',{name:'Run workflow case',exact:true}).click();
    await expect(host).toContainText('1/1 passed',{timeout:30000});
    const result=JSON.parse((await host.textContent()).split('\n').slice(1).join('\n'))[0];
    expect(result.checks.every(c=>c.passed)).toBeTruthy();
    ids.push(result.requestId);
    const view=await (await request.get('/api/approval-requests/'+result.requestId)).json();
    expect(view.status).toBe('Approved');
    expect(view.version).toBe(3);
  }
  expect(ids[0]).not.toBe(ids[1]);
  await page.screenshot({path:test.info().outputPath('REG-WF-01.png'),fullPage:true});
});

test('unified designer saves autonomous workflow with local rules only',async({page,request})=>{
  const code='AUT_UI_'+require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12);
  const schema=await request.post('/api/schemas',{data:{code,version:1,fields:[{key:'category',label:'Category',kind:'string',operators:['EQ'],options:['A'],requiredInContext:true,requiredInRule:false}]}});
  expect(schema.ok()).toBeTruthy();
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#newRule').click();
  await page.locator('#name').fill('Autonomous UI policy');
  await page.locator('#designPolicyWorkflow').click();
  await expect(page.locator('#simplePolicyPanel')).toBeHidden();
  const props=page.locator('#studioProperties');
  await props.getByRole('radio',{name:'Sequence',exact:true}).check();
  await page.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Bob');
  await page.locator('#workflowTree').getByRole('button',{name:'Approval · step-1',exact:true}).click();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Alice');
  await page.screenshot({path:test.info().outputPath('autonomous-workflow-canvas.png'),fullPage:true});
  const pending=page.waitForResponse(r=>r.url().endsWith('/api/rules')&&r.request().method()==='POST');
  await page.locator('#workflowSave').click();
  await page.locator('#saveWorkflow').click();
  const response=await pending;
  expect(response.ok(),await response.text()).toBeTruthy();
  const payload=response.request().postDataJSON();
  expect(payload.policy.expression).toBeUndefined();
  expect(payload.workflow.filter(n=>n.type==='Approval')).toHaveLength(2);
  const saved=await response.json();
  const published=await request.post('/api/rules/'+saved.id+'/'+saved.version+'/publish',{data:{name:'checker'}});
  expect(published.ok(),await published.text()).toBeTruthy();
  await page.reload();
  await navigate(page,'Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#rules .policy-card').filter({hasText:'Autonomous UI policy'}).getByRole('button',{name:'Load as new version'}).click();
  await expect(page.locator('#simplePolicyPanel')).toBeHidden();
  await expect(page.locator('#workflowTree .workflow-heading')).toHaveText(['Sequence · root','Approval · step-1','Approval · step-2']);
  await page.locator('#workflowTree').getByRole('button',{name:'Approval · step-2',exact:true}).click();
  await expect(props.getByLabel('Signer',{exact:true})).toHaveValue('Bob');
  await page.locator('#name').fill('Autonomous UI policy revised');
  const revisionPending=page.waitForResponse(r=>r.url().endsWith('/api/rules')&&r.request().method()==='POST');
  await page.locator('#workflowSave').click();
  await page.locator('#saveWorkflow').click();
  const revisionResponse=await revisionPending;
  expect(revisionResponse.ok(),await revisionResponse.text()).toBeTruthy();
  const revision=await revisionResponse.json();
  expect(revision.id).toBe(saved.id);
  expect(revision.version).toBe(saved.version+1);
  expect(revisionResponse.request().postDataJSON().policy.expression).toBeUndefined();
  await expect(page.locator('#workflowFeedback')).toContainText('Saved draft');
  await navigate(page,'Simulator');
  await page.locator('#context [data-key="category"]').selectOption('A');
  await page.locator('#savedRequests').click();
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  await pickSigner(page,'Alice');
  await page.locator('#requestStep').selectOption({index:1});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('InProgress');
  await pickSigner(page,'Bob');
  await page.locator('#requestStep').selectOption({index:2});
  await page.locator('#applyRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Approved');
});

test('autonomous designer blocks an empty local combination rule',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#newRule').click();
  await page.locator('#designPolicyWorkflow').click();
  const props=page.locator('#studioProperties');
  await props.getByLabel('Signature rule').selectOption('AND');
  await props.getByRole('button',{name:'Remove requirement',exact:true}).click();
  await expect(page.locator('#workflowFeedback')).toContainText('add at least one requirement');
  await expect(page.locator('#saveWorkflow')).toBeDisabled();
  await props.getByRole('button',{name:'Add requirement',exact:true}).click();
  await expect(page.locator('#saveWorkflow')).toBeEnabled();
});

test('visual schema editor creates and versions fields without advanced JSON',async({page,request})=>{
  const code='VIS_'+require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12);
  await page.goto('/studio.html');
  await page.locator('#newSchema').click();
  const editor=page.locator('#schemaFields');
  await editor.getByLabel('Schema code',{exact:true}).fill(code);
  await editor.getByRole('button',{name:'Add field',exact:true}).click();
  await editor.getByLabel('Field key',{exact:true}).fill('category');
  await editor.getByLabel('Label',{exact:true}).fill('Category');
  await editor.getByLabel('Allowed values',{exact:true}).click();
  const optionEntry = editor.getByRole('textbox',{name:'New allowed value'});
  for (const value of ['A','B']) {
    await optionEntry.fill(value);
    await optionEntry.press('Enter');
  }
  await optionEntry.press('Escape');
  await editor.getByLabel('Required in context',{exact:true}).check();
  const save=async()=>{
    const pending=page.waitForResponse(r=>r.url().endsWith('/api/schemas')&&r.request().method()==='POST');
    await page.locator('#saveSchema').click();
    const response=await pending;
    expect(response.ok(),await response.text()).toBeTruthy();
    await expect(page.locator('#message')).toHaveText('OK');
  };
  await save();
  const card=page.locator('#schemaList > div').filter({hasText:code+' · v1'});
  await expect(card.locator('.schema-option-summary')).toHaveText('A, B');
  await card.getByRole('button',{name:'Edit as new version'}).click();
  await expect(editor.getByLabel('Version',{exact:true})).toHaveValue('2');
  await editor.getByLabel('Operators',{exact:true}).click();
  const inOperator = editor.getByRole('button',{name:'IN',exact:true});
  await expect(inOperator).toHaveAttribute('aria-pressed','true');
  await inOperator.click();
  await expect(inOperator).toHaveAttribute('aria-pressed','false');
  await inOperator.press('Escape');
  await editor.getByLabel('Allowed values',{exact:true}).click();
  await optionEntry.fill('C');
  await editor.getByRole('button',{name:'Add option',exact:true}).click();
  await save();
  const response=await request.get('/api/schemas');
  expect(response.ok()).toBeTruthy();
  const versions=(await response.json()).filter(s=>s.code===code).sort((a,b)=>a.version-b.version);
  expect(versions.map(s=>s.fields[0].options)).toEqual([['A','B'],['A','B','C']]);
  expect(versions.map(s=>s.fields[0].operators)).toEqual([['EQ','IN'],['EQ']]);
});

test('shared signature editor supports nested combinations in both policy modes',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#newRule').click();
  const simple=page.locator('#tree');
  await simple.locator('select').first().selectOption('AND');
  await simple.getByRole('button',{name:'Add child',exact:true}).click();
  await simple.locator('select').nth(1).selectOption('OR');
  await expect(simple.getByRole('button',{name:'Add child',exact:true})).toHaveCount(2);
  await page.locator('#designPolicyWorkflow').click();
  const props=page.locator('#studioProperties');
  await expect(props.getByLabel('Signature rule').first()).toHaveValue('AND');
  await expect(props.getByLabel('Signature rule').nth(1)).toHaveValue('OR');
  await expect(props.getByRole('button',{name:'Add requirement',exact:true})).toHaveCount(2);
  await props.getByRole('button',{name:'Add requirement',exact:true}).first().click();
  await expect(props.getByRole('button',{name:'Remove requirement',exact:true})).toHaveCount(4);
  await page.screenshot({path:test.info().outputPath('shared-signature-editor.png'),fullPage:true});
});

test('autonomous canvas reorders existing steps without losing signature requirements',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#newRule').click();
  await page.locator('#designPolicyWorkflow').click();
  const props=page.locator('#studioProperties'),canvas=page.locator('#workflowTree');
  await props.getByRole('radio',{name:'Sequence',exact:true}).check();
  await props.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Bob');
  const first=canvas.getByRole('button',{name:'Approval · step-1',exact:true});
  const second=canvas.getByRole('button',{name:'Approval · step-2',exact:true});
  await second.dragTo(first);
  await expect(canvas.locator('.workflow-heading')).toHaveText(['Sequence · root','Approval · step-2','Approval · step-1']);
  await expect(props.getByLabel('Signer',{exact:true})).toHaveValue('Bob');
  await page.screenshot({path:test.info().outputPath('autonomous-canvas-reordered.png'),fullPage:true});
});

test('autonomous regression catalogue runs simple and nested workflows in batch',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Regression Tests');
  await expect(page.locator('#workflowCases > div')).toHaveCount(4);
  page.once('dialog',d=>d.accept());
  await page.locator('#runWorkflowCases').click();
  const host=page.locator('#workflowCaseResults');
  await expect(host).toContainText('4/4 passed',{timeout:30000});
  const results=JSON.parse((await host.textContent()).split('\n').slice(1).join('\n'));
  expect(results.map(r=>r.id)).toEqual(['REG-WF-01','REG-WF-02','REG-WF-03','REG-WF-04']);
  expect(results.every(r=>r.passed&&r.checks.every(c=>c.passed))).toBeTruthy();
  await navigate(page,'Test Results');
  await expect(page.locator('#workflowRunHistory summary').first()).toContainText('4/4 passed');
  await page.reload();
  await navigate(page,'Test Results');
  await expect(page.locator('#workflowRunHistory summary').first()).toContainText('4/4 passed');
  await page.locator('#workflowRunHistory summary').first().click();
  await expect(page.locator('#workflowRunHistory pre').first()).toContainText('REG-WF-04');
  await page.screenshot({path:test.info().outputPath('autonomous-regression-history.png'),fullPage:true});
});

test('autonomous nested canvas supports moving approvals between branches and prevents cycles',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#newRule').click();
  await page.locator('#designPolicyWorkflow').click();
  const props=page.locator('#studioProperties'),canvas=page.locator('#workflowTree');
  const node=(type,id)=>canvas.getByRole('button',{name:type+' · '+id,exact:true});
  await props.getByRole('radio',{name:'Sequence',exact:true}).check();
  await page.locator('#studioPalette').getByRole('button',{name:/^Parallel/}).click();
  await props.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Bob');
  await node('Parallel','step-2').click();
  await page.locator('#studioPalette').getByRole('button',{name:/^Alternative/}).click();
  await props.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Alice');
  // Keep the source and destination on screen together before pressing the mouse.
  // Scrolling mid-gesture can prevent Chromium from starting a drag at 720px.
  await node('Parallel','step-2').locator('..').evaluate(el=>el.scrollIntoView({block:'center'}));
  await expect(node('Approval','step-3')).toBeInViewport();
  await expect(canvas.locator('[data-parent="step-4"]')).toBeInViewport();
  await node('Approval','step-3').dragTo(canvas.locator('[data-parent="step-4"]'));
  const alternative=node('Alternative','step-4').locator('..');
  await expect(alternative.locator('.workflow-heading')).toHaveText(['Alternative · step-4','Approval · step-5','Approval · step-3']);
  await expect(props.getByLabel('Signer',{exact:true})).toHaveValue('Bob');
  await node('Parallel','step-2').dragTo(canvas.locator('[data-parent="step-4"]'));
  await expect(canvas.locator('.workflow-heading')).toHaveText(['Sequence · root','Approval · step-1','Parallel · step-2','Alternative · step-4','Approval · step-5','Approval · step-3']);
  await node('Parallel','step-2').click();
  await props.getByRole('button',{name:'Add approval step',exact:true}).click();
  await expect(page.locator('#saveWorkflow')).toBeEnabled();
  await page.screenshot({path:test.info().outputPath('autonomous-nested-canvas.png'),fullPage:true});
});

test('expanded autonomous designer restores navigation and preserves local signature editing',async({page})=>{
  await page.goto('/studio.html');
  await navigate(page,'Approval Policies');
  await page.locator('#newRule').click();
  await page.locator('#designPolicyWorkflow').click();
  const expand=page.locator('#expandDesigner'),props=page.locator('#studioProperties');
  await expect(page.locator('#policyDesigner #flowSelector')).toBeVisible();
  await expect(page.locator('.studio-nav #expandDesigner')).toBeVisible();
  await expand.click();
  await expect(expand).toHaveAttribute('aria-pressed','true');
  await expect(page.locator('#designerRestore #expandDesigner')).toHaveText('Restore navigation');
  await expect(page.locator('.studio-nav')).toBeHidden();
  await props.getByLabel('Signature rule').selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('Bob');
  await page.screenshot({path:test.info().outputPath('autonomous-expanded-designer.png'),fullPage:true});
  await expand.click();
  await expect(page.locator('.studio-nav')).toBeVisible();
  await expect(props.getByLabel('Signer',{exact:true})).toHaveValue('Bob');
  await expand.click();
  await page.locator('#versionsTab').click();
  await expect(page.locator('.studio-nav')).toBeVisible();
  await expect(expand).toBeHidden();
  await page.locator('#designerTab').click();
  await expect(expand).toBeVisible();
  await expand.click();
  await page.locator('#simplePolicyMode').click();
  await expect(page.locator('.studio-nav')).toBeVisible();
  await expect(expand).toBeHidden();
});

test('business user creates schema and nested workflow publishes and approves entirely through UI',async({page})=>{
  const code='BUS_'+require('node:crypto').randomUUID().replace(/-/g,'').slice(0,12);
  await page.goto('/');
  await expect(page.locator('#studioTitle')).toHaveText('Schemas');
  await page.locator('#newSchema').click();
  const editor=page.locator('#schemaFields');
  await editor.getByLabel('Schema code',{exact:true}).fill(code);
  await editor.getByRole('button',{name:'Add field',exact:true}).click();
  await editor.getByLabel('Field key',{exact:true}).fill('category');
  await editor.getByLabel('Label',{exact:true}).fill('Category');
  await editor.getByLabel('Allowed values',{exact:true}).click();
  const optionEntry = editor.getByRole('textbox',{name:'New allowed value'});
  for (const value of ['A','B']) {
    await optionEntry.fill(value);
    await optionEntry.press('Enter');
  }
  await optionEntry.press('Escape');
  await editor.getByLabel('Required in context',{exact:true}).check();
  await page.locator('#saveSchema').click();
  await expect(page.locator('#schemaList')).toContainText(code+' · v1');
  await navigate(page,'Groups & signers');
  await page.locator('#groupName').fill(code);
  await page.locator('#members').fill('RiskOne,RiskTwo,FinanceOne,LegalOne,ComplianceOne,FinalOne');
  await page.locator('#saveGroup').click();
  await expect(page.locator('#groups')).toContainText('FinalOne');
  await navigate(page,'Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#newRule').click();
  await page.locator('#name').fill(code+' approval');
  await page.locator('#addCriterion').click();
  await page.locator('#criteria select').last().selectOption('A');
  await page.locator('#designPolicyWorkflow').click();
  const props=page.locator('#studioProperties'),canvas=page.locator('#workflowTree');
  const node=(type,id)=>canvas.getByRole('button',{name:type+' · '+id,exact:true});
  const palette=type=>page.locator('#studioPalette').getByRole('button',{name:new RegExp('^'+type)}).click();
  const user=async(name)=>{await props.getByLabel('Signature rule').selectOption('USER');await props.getByLabel('Signer',{exact:true}).selectOption(name);};
  const add=()=>props.getByRole('button',{name:'Add approval step',exact:true}).click();
  await props.getByRole('radio',{name:'Sequence',exact:true}).check();
  await node('Approval','step-1').click();
  await props.getByLabel('Signature rule').selectOption('AND');
  await props.getByLabel('Signature rule').nth(1).selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).selectOption('RiskOne');
  await props.getByRole('button',{name:'Add requirement',exact:true}).click();
  await props.getByLabel('Signature rule').nth(2).selectOption('USER');
  await props.getByLabel('Signer',{exact:true}).nth(1).selectOption('RiskTwo');
  await node('Sequence','root').click();await palette('Parallel');
  await add();await user('FinanceOne');
  await node('Parallel','step-2').click();await palette('Alternative');
  await add();await user('LegalOne');
  await node('Alternative','step-4').click();await add();await user('ComplianceOne');
  await node('Sequence','root').click();await add();await user('FinalOne');
  await page.locator('#expandDesigner').click();
  await page.screenshot({path:test.info().outputPath('business-complete-workflow.png'),fullPage:true});
  await page.locator('#workflowSave').click();
  await page.locator('#saveWorkflow').click();
  await expect(page.locator('#workflowFeedback')).toContainText('Saved draft');
  await page.locator('#expandDesigner').click();
  await page.locator('#versionsTab').click();
  const rule=page.locator('#rules .policy-card').filter({hasText:code+' approval'});
  await publishDraft(page,1,code+' approval');
  await expect(rule).toContainText('Published');
  await page.reload();await navigate(page,'Approval Policies');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#rules .policy-card').filter({hasText:code+' approval'}).getByRole('button',{name:'Load as new version'}).click();
  await expect(canvas.locator('.workflow-heading')).toHaveCount(8);
  await navigate(page,'Simulator');
  await page.locator('#context [data-key="category"]').selectOption('A');
  await page.locator('#savedRequests').click();
  await page.locator('#requestResource').fill(code);
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  const sign=async(actor,id,status)=>{
    await pickSigner(page,actor);
    const step=page.locator('#requestStep');
    const value=await step.locator('option').evaluateAll((options,id)=>options.find(o=>o.value.endsWith('/'+id))?.value,id);
    expect(value).toBeTruthy();
    await step.selectOption(value);
    const response=page.waitForResponse(r=>r.url().endsWith('/commands')&&r.request().method()==='POST');
    await page.locator('#applyRequest').click();
    expect((await response).ok()).toBeTruthy();
    await expect(page.locator('#requestStatus')).toContainText(status);
  };
  await sign('RiskOne','step-1','InProgress');
  await sign('RiskTwo','step-1','InProgress');
  await sign('ComplianceOne','step-6','InProgress');
  await sign('FinanceOne','step-3','InProgress');
  await sign('FinalOne','step-7','Approved');
  await page.screenshot({path:test.info().outputPath('business-complete-approval.png'),fullPage:true});
});

test('policy selection explains exclusions in both modes and survives workflow reload', async ({page,request})=>{
  const code='WHY_'+require('node:crypto').randomUUID().replaceAll('-','');
  const field={key:'category',label:'Category',kind:'string',operators:['EQ'],options:['A','B'],requiredInContext:true,requiredInRule:false};
  expect((await request.post('/api/schemas',{data:{code,version:1,fields:[field]}})).ok()).toBeTruthy();
  async function publish(name,priority,value,workflow=false){
    const requirement={type:'USER',target:'Alice'};
    const policy={name,priority,criteria:[{key:'category',op:'EQ',values:[value]}]};
    const data={code,schemaVersion:1,actor:'maker',policy};
    if(workflow)data.workflow=[{id:'root',type:'Approval',position:0,requirement}];
    else policy.expression=requirement;
    const saved=await request.post('/api/rules',{data});
    expect(saved.ok(),await saved.text()).toBeTruthy();
    const rule=await saved.json();
    expect((await request.post('/api/rules/'+rule.id+'/'+rule.version+'/publish',{data:{name:'checker'}})).ok()).toBeTruthy();
  }
  await publish('Preferred',10,'A');
  await publish('Lower',5,'A');
  await publish('Mismatch',20,'B');
  await page.goto('/studio.html');
  await navigate(page,'Simulator');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#context [data-key="category"]').selectOption('A');
  async function verify(host){
    await expect(host.getByText('Why these policies apply',{exact:true})).toBeVisible();
    for(const [name,reason] of [['Preferred','Selected'],['Lower','Lower priority'],['Mismatch','Criteria not matched']]){
      const summary=host.locator('summary').filter({hasText:new RegExp('^'+name+' ·.* — '+reason+'$')});
      await expect(summary).toBeVisible();
      await summary.click();
      await expect(summary.locator('..')).toContainText('Category');
      await expect(summary.locator('..')).toContainText('actual: "A"');
    }
    await expect(host.locator('details').filter({hasText:'Mismatch'})).toContainText('expected: EQ B');
  }
  await page.locator('#startSimulation').click();
  await page.locator('#simulate').click();
  await verify(page.locator('#policySelection'));
  await page.locator('#policySelection').screenshot({path:test.info().outputPath('combination-selection-explanation.png')});
  await publish('Workflow alternative',10,'A',true);
  await page.reload();
  await navigate(page,'Simulator');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#context [data-key="category"]').selectOption('A');
  await page.locator('#savedRequests').click();
  await page.locator('#startRequest').click();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  const id=await page.locator('#requestId').inputValue();
  const host=page.locator('#requestSteps');
  await verify(host);
  await expect(host.locator('summary').filter({hasText:/^Workflow alternative ·.* — Selected$/})).toBeVisible();
  await host.screenshot({path:test.info().outputPath('workflow-selection-explanation.png')});
  await page.reload();
  await navigate(page,'Simulator');
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);
  await page.locator('#loadRequest').click();
  await verify(host);
});

test('draft simulation uses shared execution without publication or operational request',async({page,request})=>{
  const code='DRAFT_'+require('node:crypto').randomUUID().replaceAll('-','');
  const field={key:'category',label:'Category',kind:'string',operators:['EQ'],options:['A','B'],requiredInContext:true,requiredInRule:false};
  expect((await request.post('/api/schemas',{data:{code,version:1,fields:[field]}})).ok()).toBeTruthy();
  const requirement={type:'USER',target:'Alice'};
  async function save(workflow){
    const policy={name:workflow?'Draft workflow':'Draft combination',priority:10,criteria:[{key:'category',op:'EQ',values:['A']}]};
    const data={code,schemaVersion:1,actor:'maker',policy};
    if(workflow)data.workflow=[{id:'root',type:'Sequence',position:0},{id:'first',parentId:'root',type:'Approval',position:0,requirement},{id:'last',parentId:'root',type:'Approval',position:1,requirement:{type:'USER',target:'Bob'}}];
    else policy.expression=requirement;
    const response=await request.post('/api/rules',{data});
    expect(response.ok(),await response.text()).toBeTruthy();
    return response.json();
  }
  const combination=await save(false), workflow=await save(true);
  await page.goto('/studio.html');
  await navigate(page,'Simulator');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#simulationDraft').selectOption(combination.id+'/'+combination.version);
  await page.locator('#context [data-key="category"]').selectOption('A');
  await expect(page.locator('#requestResource')).toBeHidden();
  await expect(page.locator('#requestId')).toBeHidden();
  await expect(page.locator('#simulate')).toBeHidden();
  await page.locator('#startSimulation').click();
  await pickSigners(page,'Alice');
  await page.locator('#simulate').click();
  await expect(page.locator('#decision')).toHaveText('Approved (true)');
  await page.screenshot({path:test.info().outputPath('draft-combination-simulation.png'),fullPage:true});
  await page.locator('#simulationDraft').selectOption(workflow.id+'/'+workflow.version);
  await expect(page.locator('#simulate')).toBeHidden();
  await expect(page.getByRole('combobox',{name:'Signers',exact:true})).toBeHidden();
  await page.locator('#requestResource').fill(code);
  const start=page.waitForResponse(r=>r.url().endsWith('/api/approval-simulations')&&r.request().method()==='POST');
  await page.locator('#startSimulation').click();
  const started=await start;
  expect(started.ok(),await started.text()).toBeTruthy();
  const initial=await started.json();
  await expect(page.locator('#requestStatus')).toContainText('Pending');
  await expect(page.locator('#requestId')).toHaveValue('');
  const sign=async(actor,id,status)=>{
    await pickSigner(page,actor);
    const step=page.locator('#requestStep');
    const value=await step.locator('option').evaluateAll((options,id)=>options.find(o=>o.value.endsWith('/'+id))?.value,id);
    await step.selectOption(value);
    const pending=page.waitForResponse(r=>r.url().endsWith('/api/approval-simulations')&&r.request().method()==='POST');
    await page.locator('#applyRequest').click();
    const response=await pending;
    expect(response.ok(),await response.text()).toBeTruthy();
    await expect(page.locator('#requestStatus')).toContainText(status);
    return response.json();
  };
  const signed=await sign('Alice','first','InProgress');
  expect(signed.snapshot.contextProvenance[0].commandId).not.toBe(initial.snapshot.contextProvenance[0].commandId);
  // A replay must still refuse a different origin or context and keep Alice's progress.
  for(const change of [snapshot=>snapshot.contextProvenance[0].actor='Other',snapshot=>snapshot.context.category='B']){
    await page.route('**/api/approval-simulations',async route=>{
      const response=await route.fetch();
      const view=await response.json();
      change(view.snapshot);
      await route.fulfill({response,json:view});
    },{times:1});
    await pickSigner(page,'Bob');
    await page.locator('#applyRequest').click();
    await expect(page.locator('#message')).toContainText('Configuration changed during simulation');
    await expect(page.locator('#requestStatus')).toContainText('InProgress · version 2');
  }
  const final=await sign('Bob','last','Approved');
  await expect(page.locator('#requestStatus')).toContainText('Draft simulation (not saved)');
  expect((await request.get('/api/approval-requests/'+initial.id)).status()).toBe(404);
  expect((await request.get('/api/approval-requests/'+final.id)).status()).toBe(404);
  const rows=await (await request.get('/api/rules')).json();
  expect(rows.filter(r=>[combination.id,workflow.id].includes(r.id)).map(r=>r.status)).toEqual(['Draft','Draft']);
  await page.screenshot({path:test.info().outputPath('draft-workflow-simulation.png'),fullPage:true});
});

test('business workflow test case is authored graphically and replayed from server history',async({page,request})=>{
  const code='CASE_'+require('node:crypto').randomUUID().replaceAll('-','');
  const field={key:'category',label:'Category',kind:'string',operators:['EQ'],options:['A'],requiredInContext:true,requiredInRule:false};
  expect((await request.post('/api/schemas',{data:{code,version:1,fields:[field]}})).ok()).toBeTruthy();
  const saved=await request.post('/api/rules',{data:{code,schemaVersion:1,actor:'maker',policy:{name:code,priority:10,criteria:[{key:'category',op:'EQ',values:['A']}]},workflow:[{id:'root',type:'Sequence',position:0},{id:'first',parentId:'root',type:'Approval',position:0,requirement:{type:'USER',target:'Alice'}},{id:'last',parentId:'root',type:'Approval',position:1,requirement:{type:'USER',target:'Bob'}}]}});
  expect(saved.ok(),await saved.text()).toBeTruthy();
  const rule=await saved.json();
  await page.goto('/studio.html');
  await navigate(page,'Test Cases');
  await page.locator('#type').selectOption({label:code+' v1'});
  await page.locator('#context [data-key="category"]').selectOption('A');
  await page.locator('#testName').fill(code);
  await page.locator('#testSuite').fill(code);
  await page.locator('#testMode').selectOption('workflow');
  for(const [actor,step,status,outcome] of [['Bob','last','Pending','Refused'],['Alice','first','InProgress','Accepted'],['Bob','last','Approved','Accepted']]){
    await page.locator('#addTestAction').click();
    const row=page.locator('#testActions .node').last();
    await row.getByLabel('Signer',{exact:true}).selectOption(actor);
    await row.getByLabel('Approval step',{exact:true}).selectOption(step);
    await row.getByLabel('Expected status',{exact:true}).selectOption(status);
    await row.getByLabel('Expected outcome').selectOption(outcome);
  }
  await page.screenshot({path:test.info().outputPath('workflow-test-author.png'),fullPage:true});
  await page.locator('#saveTest').click();
  const card=page.locator('#testCases > div').filter({hasText:code});
  await expect(card).toBeVisible();
  await page.locator('#testDraft').selectOption(rule.id+'/'+rule.version);
  await card.getByRole('button',{name:'Run case'}).click();
  await expect(page.locator('#testResults')).toContainText('1/1 passed');
  await page.reload();
  await navigate(page,'Test Results');
  await expect(page.locator('#testHistory')).toContainText(code);
  await page.locator('#testHistory > div').filter({hasText:code}).getByRole('button',{name:'Details'}).first().click();
  await expect(page.locator('#testResults')).toContainText('InProgress');
  await expect(page.locator('#businessTestResults')).toContainText('PASS');
  await expect(page.locator('#businessTestResults')).toContainText('Expected: Refused / Pending');
  await expect(page.locator('#businessTestResults')).toContainText('Actual: Accepted / Approved');
  await expect(page.locator('#testResults')).toBeHidden();
  await page.screenshot({path:test.info().outputPath('workflow-test-server-history.png'),fullPage:true});
  await navigate(page,'Test Cases');
  await page.locator('#testCaseSearch').fill(code);
  await expect(page.locator('#testCases > div:visible')).toHaveCount(1);
  await page.locator('#testCaseSearch').fill('nonexistent-'+code);
  await expect(page.locator('#testCases > div:visible')).toHaveCount(0);
});
