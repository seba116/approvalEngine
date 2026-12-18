const {pickSigners} = require('./simulator-helpers');
const {
  test,
  expect
} = require('@playwright/test');
const id = (p, s) => p.locator('#' + s);

async function navigate(p, name) {
  await id(p, 'studioNav').getByRole('button', { name, exact: true }).click();
  await expect(id(p, 'studioTitle')).toHaveText(name);
}

async function type(p, code) {
  await id(p, 'type').selectOption({
    label: code + ' v1'
  });
}

async function evaluate(p, approved) {
  await id(p, 'simulate').click();
  await expect(id(p, 'decision')).toHaveText(approved ? 'Approved (true)' : 'Denied (false)');
  await expect(id(p, 'result')).toContainText('"approved": ' + approved);
}

async function preview(p) {
  const definition = id(p, 'preview');
  if (!await definition.isVisible()) await p.locator('#simplePolicyPanel summary').click();
  await expect(definition).toBeVisible();
  return JSON.parse(await definition.innerText());
}
test.beforeEach(async({
  page
}) => {
  await page.goto('/studio.html');
  await expect(id(page, 'message')).toHaveText('OK');
});
test('approval flow controls the rule list and simulator fields', async({
  page: p
}) => {
  await navigate(p, 'Approval Policies');
  await expect(id(p, 'type').locator('option')).toHaveCount(2);
  await expect(id(p, 'type').locator('option').filter({
    hasText: 'PAYMENT_VALIDATION v1'
  })).toHaveCount(1);
  await expect(id(p, 'type').locator('option').filter({
    hasText: 'DOCUMENT_SIGNATURE v1'
  })).toHaveCount(1);
  await p.getByLabel('Approval flow').selectOption({ label: 'PAYMENT_VALIDATION v1' });
  await expect(id(p, 'rules')).toContainText('High value EUR');
  await expect(id(p, 'rules')).not.toContainText('High value contract');
  await navigate(p, 'Simulator');
  await expect(p.locator('[data-key=amount]')).toBeVisible();
  await p.locator('[data-key=amount]').fill('100000');
  await id(p, 'startSimulation').click();
  await pickSigners(p, 'John');
  await evaluate(p, true);

  await navigate(p, 'Approval Policies');
  await p.getByLabel('Approval flow').selectOption({ label: 'DOCUMENT_SIGNATURE v1' });
  await expect(id(p, 'rules')).toContainText('High value contract');
  await expect(id(p, 'rules')).not.toContainText('High value EUR');
  await navigate(p, 'Simulator');
  await expect(p.locator('[data-key=contractValue]')).toBeVisible();
  await expect(id(p, 'decision')).toHaveText('');
  await expect(id(p, 'resultDetails')).toBeHidden();
});
test('payment boundary and high priority cannot fall back', async({
  page: p
}) => {
  await navigate(p, 'Simulator');
  await type(p, 'PAYMENT_VALIDATION');
  await p.locator('[data-key=amount]').fill('100000');
  await id(p, 'startSimulation').click();
  await pickSigners(p, 'John');
  await evaluate(p, true);
  await p.locator('[data-key=amount]').fill('150000');
  await id(p, 'startSimulation').click();
  await evaluate(p, false);
  await expect(id(p, 'result')).toContainText('High value EUR');
  await pickSigners(p, 'Sarah');
  await evaluate(p, true);
});
test('alternative payment path requires distinct signers', async({
  page: p
}) => {
  await navigate(p, 'Simulator');
  await type(p, 'PAYMENT_VALIDATION');
  await p.locator('[data-key=amount]').fill('150000');
  await id(p, 'startSimulation').click();
  await pickSigners(p, 'John', 'Alice');
  await evaluate(p, false);
  await pickSigners(p, 'Bob');
  await evaluate(p, true);
});

test('signer search filters names and supports keyboard selection and removal', async ({page}) => {
  await navigate(page, 'Simulator');
  await type(page, 'PAYMENT_VALIDATION');
  await page.locator('[data-key=amount]').fill('150000');
  const search = page.getByRole('combobox', {name:'Signers', exact:true});
  await expect(search).toBeHidden();
  await expect(id(page, 'requestResource')).toBeHidden();
  await id(page, 'startSimulation').click();
  await search.fill('jOh');
  const list = page.getByRole('listbox', {name:'Signers', exact:true});
  await expect(list.getByRole('option', {name:'John', exact:true})).toBeVisible();
  await expect(list.getByRole('option', {name:'Sarah', exact:true})).toHaveCount(0);
  await search.press('Enter');
  await search.press('Escape');
  await pickSigners(page, 'Sarah');
  await evaluate(page, true);
  await page.getByRole('button', {name:'Remove John', exact:true}).click();
  await expect(page.getByRole('button', {name:'Remove Sarah', exact:true})).toBeVisible();
  await evaluate(page, false);
});

test('document schema renders typed controls and distinct legal approval', async({
  page: p
}) => {
  await navigate(p, 'Simulator');
  await type(p, 'DOCUMENT_SIGNATURE');
  await p.locator('[data-key=documentType]').selectOption('CONTRACT');
  await p.locator('[data-key=contractValue]').fill('750000');
  await p.locator('[data-key=legalReview]').selectOption('true');
  await id(p, 'startSimulation').click();
  await pickSigners(p, 'John', 'David');
  await evaluate(p, false);
  await pickSigners(p, 'Emma');
  await evaluate(p, true);
});

test('business test replay preserves numeric, text, and boolean inputs', async({ page: p }) => {
  await navigate(p, 'Test Cases');
  await type(p, 'DOCUMENT_SIGNATURE');
  await p.locator('[data-key=documentType]').selectOption('CONTRACT');
  await p.locator('[data-key=contractValue]').fill('750000.01');
  await p.locator('[data-key=legalReview]').selectOption('true');
  await pickSigners(p, 'John', 'David', 'Emma');

  const caseName = 'High value contract with legal sign-off';
  await id(p, 'testSuite').fill('Typed context');
  await id(p, 'testName').fill(caseName);
  await id(p, 'testExpected').selectOption('true');
  await id(p, 'saveTest').click();

  const savedCase = id(p, 'testCases').locator('div').filter({ hasText: caseName });
  await expect(savedCase).toBeVisible();
  await p.reload();
  await navigate(p, 'Regression Tests');
  await savedCase.getByRole('button', { name: 'Load inputs' }).click();
  await expect(id(p, 'studioTitle')).toHaveText('Test Cases');
  await expect(p.locator('[data-key=documentType]')).toHaveValue('CONTRACT');
  await expect(p.locator('[data-key=contractValue]')).toHaveValue('750000.01');
  await expect(p.locator('[data-key=legalReview]')).toHaveValue('true');

  for (const actor of ['John', 'David', 'Emma'])
    await expect(p.getByRole('button', {name:'Remove ' + actor, exact:true})).toBeVisible();
  await savedCase.getByRole('button', { name: 'Run case' }).click();
  await expect(id(p, 'testSuite')).toBeVisible();
  await expect(id(p, 'testSuite')).toHaveValue('Typed context');
  await expect(id(p, 'businessTestResults')).toContainText('1/1 passed');
  await p.getByText('Technical result details', {exact:true}).click();
  await expect(id(p, 'testResults')).toContainText('1/1 passed');
  const historyEntry = id(p, 'testHistory').locator('div').filter({ hasText: caseName });
  await historyEntry.getByRole('button', { name: 'Details' }).click();
  await expect(id(p, 'testResults')).not.toContainText('1/1 passed');
  const details = JSON.parse(await id(p, 'testResults').innerText());
  expect(details.actual.approved).toBe(true);
  expect(details.test.input.context).toEqual({ documentType: 'CONTRACT', contractValue: 750000.01, legalReview: true });
});

test('criteria editor changes operators and removes criteria', async({
  page: p
}) => {
  await navigate(p, 'Approval Policies');
  await type(p, 'PAYMENT_VALIDATION');
  await id(p, 'designerTab').click();
  const row = p.locator('#criteria > div').first();
  await expect(row.locator('select').nth(1).locator('option')).toHaveCount(1);
  await expect(row.locator('select').nth(1)).toHaveValue('BETWEEN');
  await row.locator('input').nth(0).fill('100');
  await row.locator('input').nth(1).fill('200');
  expect((await preview(p)).criteria[0]).toEqual({
    key: 'amount',
    op: 'BETWEEN',
    values: [100, 200]
  });
  const infinity = row.getByRole('button', {name:'Unlimited upper bound'});
  await infinity.click();
  await expect(row.getByLabel('Upper bound',{exact:true})).toHaveValue('∞');
  expect((await preview(p)).criteria[0].values).toEqual([100]);
  await infinity.click();
  await expect(row.getByLabel('Upper bound',{exact:true})).toHaveValue('200');
  await expect(row.locator('select').first()).toBeDisabled();
  await expect(row.getByRole('button', {
    name: 'Remove'
  })).toHaveCount(0);
  await id(p, 'addCriterion').click();
  const optional = p.locator('#criteria > div').last();
  await optional.locator('select').first().selectOption('currency');
  await optional.locator('select').nth(1).selectOption('IN');
  await optional.locator('input').fill('EUR');
  expect((await preview(p)).criteria[1]).toEqual({
    key: 'currency',
    op: 'IN',
    values: ['EUR']
  });
  await optional.getByRole('button', {
    name: 'Remove'
  }).click();
  expect((await preview(p)).criteria).toHaveLength(1);
});
test('recursive expression supports AND OR USER N_OF ALL_OF', async({
  page: p
}) => {
  await navigate(p, 'Approval Policies');
  await id(p, 'designerTab').click();
  const root = p.locator('#tree > .node');
  await root.locator(':scope > select').first().selectOption('AND');
  await root.locator(':scope > button').filter({
    hasText: 'Add child'
  }).click();
  const first = root.locator(':scope > .node').nth(0), second = root.locator(':scope > .node').nth(1);
  await first.locator(':scope > select').first().selectOption('OR');
  await first.locator(':scope > button').filter({
    hasText: 'Add child'
  }).click();
  const a = first.locator(':scope > .node').nth(0), b = first.locator(':scope > .node').nth(1);
  await a.locator(':scope > select').first().selectOption('USER');
  await a.locator(':scope > select').nth(1).selectOption('John');
  await b.locator(':scope > select').first().selectOption('ALL_OF');
  await b.locator(':scope > select').nth(1).selectOption('Legal');
  await second.locator(':scope > select').nth(1).selectOption('Treasury');
  await second.locator(':scope > input').fill('2');
  const n = (await preview(p)).expression;
  expect(n.type).toBe('AND');
  expect(n.children[0].type).toBe('OR');
  expect(n.children[0].children.map(x => x.target)).toEqual(['John','Legal']);
  expect(n.children[0].children.map(x => x.type)).toEqual(['USER', 'ALL_OF']);
  expect(n.children[1]).toMatchObject({
    type: 'N_OF',
    target: 'Treasury',
    n: 2
  });
  await b.locator(':scope > button').filter({
    hasText: 'Remove'
  }).click();
  expect((await preview(p)).expression.children[0].children).toHaveLength(1);
});
test('invalid rule shows validation feedback', async({
  page: p
}) => {
  await navigate(p, 'Approval Policies');
  await id(p, 'designerTab').click();
  await id(p, 'name').fill('');
  await id(p, 'saveRule').click();
  await expect(id(p, 'message')).toContainText('Name required');
});
test('platform schema and corporate group persist and drive new rule lifecycle', async({
  page: p
}) => {
  const code = 'UI_CUSTOM';
  await id(p, 'newSchema').click();
  await p.getByText('Advanced JSON', {exact:true}).click();
  await id(p, 'schema').fill(JSON.stringify({
    code,
    version: 1,
    fields: [{
      key: 'category',
      label: 'Category',
      kind: 'string',
      operators: ['EQ'],
      options: ['A', 'B']
    }]
  }));
  await id(p, 'saveSchema').click();
  await expect(id(p, 'type').locator('option')).toContainText([code + ' v1']);
  await navigate(p, 'Groups & signers');
  await id(p, 'groupName').fill('UIReviewers');
  await id(p, 'members').fill('UIAlice, UIBob');
  await id(p, 'saveGroup').click();
  await expect(id(p, 'groups')).toContainText('UIAlice');
  await expect(id(p, 'groupCards')).toContainText('UIBob');
  await navigate(p, 'Approval Policies');
  await type(p, code);
  await id(p, 'newRule').click();
  await id(p, 'name').fill('UI approval');
  await id(p, 'addCriterion').click();
  const root = p.locator('#tree > .node');
  await root.locator(':scope > select').nth(1).selectOption('UIReviewers');
  await root.locator(':scope > input').fill('2');
  await id(p, 'saveRule').click();
  await id(p, 'versionsTab').click();
  const version = (number, status) => p.locator(
    `#rules .policy-card[data-version="${number}"][data-status="${status}"]`
  ).filter({hasText:'UI approval'});
  const publish = async number => {
    const row = version(number, 'Draft');
    await expect(row).toBeVisible();
    const details = row.locator('.policy-toggle');
    if (await details.getAttribute('aria-expanded') === 'false') await details.click();
    await row.getByRole('button', {name:'Publish', exact:true}).click();
  };
  await id(p, 'checkerSettings').locator('summary').click();
  await id(p, 'checker').fill('maker');
  await publish(1);
  await expect(id(p, 'message')).toContainText('Separate checker required');
  await id(p, 'checker').fill('checker');
  await publish(1);
  await expect(version(1, 'Published')).toBeVisible();
  await p.reload();
  await expect(id(p, 'message')).toHaveText('OK');
  await navigate(p, 'Simulator');
  await type(p, code);
  await id(p, 'startSimulation').click();
  await pickSigners(p, 'UIAlice');
  await evaluate(p, false);
  await pickSigners(p, 'UIBob');
  await evaluate(p, true);
  await p.locator('[data-key=category]').selectOption('B');
  await id(p, 'startSimulation').click();
  await evaluate(p, false);
  await navigate(p, 'Approval Policies');
  await version(1, 'Published').getByRole('button', {name:'Load as new version'}).click();
  await id(p, 'saveRule').click();
  await id(p, 'versionsTab').click();
  await publish(2);
  await expect(version(2, 'Published')).toBeVisible();
  await expect(version(1, 'Superseded')).toBeHidden();
  await id(p, 'policyStatus').selectOption('all');
  await expect(version(1, 'Superseded')).toBeVisible();
  await expect(version(2, 'Published')).toBeVisible();
});
