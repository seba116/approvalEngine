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
