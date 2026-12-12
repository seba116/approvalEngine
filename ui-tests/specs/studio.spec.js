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
