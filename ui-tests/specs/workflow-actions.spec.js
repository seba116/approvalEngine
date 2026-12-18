const {test, expect} = require('@playwright/test');

async function openDesigner(page) {
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  await page.getByRole('button', {name:'Approval Policies'}).click();
  await page.locator('#type').selectOption({label:'PAYMENT_VALIDATION v1'});
  await expect(page.locator('#message')).toHaveText('OK');
  await page.locator('#newRule').click();
  await page.locator('#tree').getByLabel('Signer group').selectOption('CEO');
  await page.locator('#designPolicyWorkflow').click();
  const tree = page.locator('#workflowTree'), props = page.locator('#studioProperties');
  return {
    props, headings:tree.locator('.workflow-heading'),
    node:name => tree.getByRole('button', {name, exact:true}),
    type:name => props.getByRole('radio', {name, exact:true}),
    action:name => props.getByRole('button', {name, exact:true})
  };
}

test('A group explains its type constraints and can keep its only approval intact', async ({page}) => {
  const {props, headings, node, type, action} = await openDesigner(page);
  await props.getByLabel('Required signatures').fill('2');
  await props.getByLabel('Required signatures').blur();
  await type('Sequence').check();
  await expect(type('Sequence')).toBeChecked();
  await expect(type('Approval')).toBeDisabled();
  await expect(props.getByRole('group', {name:'Node type'})).toHaveAccessibleDescription(
    /An Approval cannot contain other steps.*Keep only child.*step-1/);
  await expect(action('Keep only child')).toBeVisible();
  await type('Parallel').check();
  await expect(props.getByRole('radio', {checked:true})).toHaveCount(1);
  await node('Approval · step-1').click();
  await expect(action('Remove step')).toBeDisabled();
  await node('Approval · step-1').press('Delete');
  await node('Parallel · root').click();
  page.once('dialog', dialog => dialog.dismiss());
  await action('Keep only child').click();
  await expect(headings).toHaveText(['Parallel · root','Approval · step-1']);
  page.once('dialog', dialog => dialog.accept());
  await action('Keep only child').click();
  await expect(headings).toHaveText(['Approval · step-1']);
  await expect(type('Approval')).toBeChecked();
  await expect(props.getByLabel('Signer group')).toHaveValue('CEO');
  await expect(props.getByLabel('Required signatures')).toHaveValue('2');
});

test('Step actions target the right-clicked node and shortcuts leave text editing alone', async ({page}) => {
  const {props, headings, node, type, action} = await openDesigner(page);
  await type('Sequence').check();
  await action('Add approval step').click();
  const label = props.getByLabel('Step label');
  const dialogs = [];
  const unexpected = dialog => { dialogs.push(dialog.message()); return dialog.dismiss(); };
  page.on('dialog', unexpected);
  await label.fill('XFinance');
  await label.press('Home');
  await label.press('Delete');
  await label.press('ArrowUp');
  await label.press('ArrowDown');
  await expect(label).toBeFocused();
  await expect(label).toHaveValue('Finance');
  page.off('dialog', unexpected);
  expect(dialogs).toEqual([]);
  const first = node('Approval · step-1'), second = node('Approval · Finance');
  await expect(second).toHaveAttribute('aria-pressed','true');
  await expect(headings).toHaveText(['Sequence · root','Approval · step-1','Approval · Finance']);
  const menu = page.getByRole('menu', {name:'Step actions'});
  await first.click({button:'right'});
  await expect(first).toHaveAttribute('aria-pressed','true');
  await expect(menu.getByRole('menuitem',{name:'Move up'})).toBeDisabled();
  await menu.getByRole('menuitem',{name:'Move down'}).click();
  await expect(headings).toHaveText(['Sequence · root','Approval · Finance','Approval · step-1']);
  await first.press('Shift+F10');
  await expect(menu).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(menu).toBeHidden();
  await expect(first).toBeFocused();
  let bottom = -Infinity;
  for (const name of ['Move up','Move down','Remove step']) {
    await expect(action(name).locator('svg')).toBeVisible();
    const box = await action(name).boundingBox();
    expect(box.y).toBeGreaterThanOrEqual(bottom);
    bottom = box.y + box.height;
  }
  await first.press('ArrowUp');
  await expect(headings).toHaveText(['Sequence · root','Approval · step-1','Approval · Finance']);
  await first.press('ArrowDown');
  await expect(headings).toHaveText(['Sequence · root','Approval · Finance','Approval · step-1']);
  page.once('dialog', dialog => dialog.dismiss());
  await first.press('Delete');
  await expect(first).toBeVisible();
  page.once('dialog', dialog => dialog.accept());
  await first.press('Delete');
  await expect(headings).toHaveText(['Sequence · root','Approval · Finance']);
  await expect(action('Keep only child')).toBeEnabled();
});

test('Decision keyboard and drag moves carry the condition without moving the fallback', async ({page}) => {
  const {props, node, type, action} = await openDesigner(page);
  await type('Decision').check();
  await props.getByLabel('On No Match').selectOption('Workflow');
  const values = page.locator('#branchEditors').getByLabel('Value 1');
  await values.first().fill('100');
  await action('Add branch').click();
  await values.last().fill('200');
  const route = async () => JSON.parse(await page.locator('#workflowPreview').textContent()).root.decision;
  const original = await route();
  const [a,b] = original.branches.map(branch => node('Approval · ' + branch.workflow.id));
  await b.press('ArrowUp');
  await expect(b).toBeFocused();
  expect(await route()).toEqual({...original,branches:[...original.branches].reverse()});
  await b.evaluate(heading => heading.scrollIntoView({block:'center'}));
  await a.dragTo(b);
  expect(await route()).toEqual(original);
  await node('Approval · ' + original.onNoMatch.workflow.id).click();
  await expect(action('Remove branch')).toHaveCount(0);
});
