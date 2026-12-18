const {test,expect}=require('@playwright/test');

// The real secure HTTP authentication/CSRF path is exercised by SecuredApiTests.
// Here the isolated demo server only serves the Studio assets; all API calls
// are intercepted so no demo data is used as security evidence.
test('secure Studio binds the actor and selected tenant and distinguishes permissions',async({page})=>{
  const a='11111111-1111-4111-8111-111111111111';
  const b='22222222-2222-4222-8222-222222222222';
  const principal='33333333-3333-4333-8333-333333333333';
  let calls=[];
  await page.route('**/auth/session',route=>route.fulfill({json:{mode:'Secure',principalId:principal,csrf:'test-csrf',tenants:[
    {id:a,name:'Tenant A',permissions:['ReadSchema']},
    {id:b,name:'Tenant B',permissions:['ReadSchema','ManageSchema']}
  ]}}));
  await page.route('**/api/**',route=>{
    calls.push({path:new URL(route.request().url()).pathname,method:route.request().method(),headers:route.request().headers()});
    return route.fulfill({json:[]});
  });
  await page.goto('/studio.html');
  const picker=page.getByRole('region',{name:'Authenticated tenant'}).locator('select');
  await expect(picker).toBeVisible();
  await expect(page.locator('#saveSchema')).toBeDisabled();
  await picker.selectOption(a);
  await expect(picker).toHaveValue(a);
  await expect.poll(()=>calls.some(c=>c.path==='/api/schemas'&&c.headers['x-approval-tenant']===a)).toBeTruthy();
  await expect(page.locator('#maker')).toHaveValue(principal);
  await expect(page.locator('#maker')).toHaveAttribute('readonly','');
  await expect(page.locator('#saveSchema')).toBeDisabled();
  await expect(page.locator('#startRequest')).toBeDisabled();
  await picker.selectOption(b);
  await expect(picker).toHaveValue(b);
  await expect.poll(()=>calls.some(c=>c.path==='/api/schemas'&&c.headers['x-approval-tenant']===b)).toBeTruthy();
  await expect(page.locator('#saveSchema')).toBeEnabled();
  await page.locator('#saveSchema').click();
  await expect.poll(()=>calls.some(c=>c.path==='/api/schemas'&&c.method==='POST'&&c.headers['x-approval-tenant']===b&&c.headers['x-approval-csrf']==='test-csrf')).toBeTruthy();
});

test('A request signer can load a frozen request without schema access and cannot change identity', async ({page})=>{
  const tenant='11111111-1111-4111-8111-111111111111';
  const principal='33333333-3333-4333-8333-333333333333';
  const id='44444444-4444-4444-8444-444444444444';
  await page.addInitScript(value => sessionStorage.setItem('approvalTenant',value),tenant);
  await page.route('**/auth/session',route=>route.fulfill({json:{
    mode:'Secure', principalId:principal, csrf:'token',
    tenants:[{id:tenant,name:'Team',permissions:['ReadRequest','SignRequest']}]
  }}));
  const rule={id:'55555555-5555-4555-8555-555555555555',version:1,
    policy:{name:'Expense',priority:10,expression:{type:'USER',target:principal}}};
  const view={id,resourceId:'expense-1',resourceVersion:'1',version:1,status:'Pending',
    snapshot:{code:'EXPENSE',schemaVersion:1,contextRevision:1,context:{amount:50},
      groups:{Finance:[principal,'Another']},rules:[rule],
      selection:[{name:'Expense',version:1,priority:10,reason:'Selected',
        criteria:[{key:'amount',matched:true,actual:50,operator:'GT',expected:[10]}]}]},
    events:[],workflows:[],activeStepIds:[]};
  const calls=[];
  await page.route('**/api/**',route=>{
    const path=new URL(route.request().url()).pathname;
    calls.push(path);
    return route.fulfill({json:path==='/api/approval-requests/'+id?view:[]});
  });
  await page.goto('/studio.html');
  await page.getByRole('button',{name:'Simulator',exact:true}).click();
  await page.locator('#savedRequests').click();
  await page.locator('#requestId').fill(id);
  await page.locator('#loadRequest').click();
  const signer=page.getByRole('combobox',{name:'Signer',exact:true});
  await expect(signer).toHaveValue(principal);
  await expect(signer).toBeDisabled();
  await expect(page.locator('#applyRequest')).toBeEnabled();
  await page.locator('#requestAction').selectOption('reject');
  await expect(page.locator('#applyRequest')).toBeDisabled();
  await expect(page.locator('#requestSteps')).toContainText('amount');
  expect(calls).not.toContain('/api/schemas');
});
