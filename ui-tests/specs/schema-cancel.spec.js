const {test, expect} = require('@playwright/test');
const {randomUUID} = require('node:crypto');

async function openSchemas(page) {
  const writes = [];
  page.on('request', request => {
    if (request.url().endsWith('/api/schemas') && request.method() !== 'GET') writes.push(request.method());
  });
  await page.goto('/studio.html');
  await expect(page.locator('#message')).toHaveText('OK');
  const editor = page.locator('.schema-authoring');
  const version = page.locator('.schema-version').filter({hasText:'DOCUMENT_SIGNATURE · v1'});
  const cards = editor.locator('.schema-field-card');
  const cancel = editor.getByRole('button', {name:'Cancel all changes'});
  const source = editor.getByLabel('Schema JSON');
  return {editor, version, cards, cancel, source, writes};
}

test('Cancel changes restores one field after a rename, type change and sibling deletion', async ({page}) => {
  const {version, cards, source, writes} = await openSchemas(page);
  await version.getByRole('button', {name:'Edit', exact:true}).click();
  const original = JSON.parse(await source.inputValue());
  await cards.first().getByRole('button', {name:'Remove field'}).click();
  const field = cards.first();
  const cancel = field.getByRole('button', {name:'Cancel changes', exact:true});
  await expect(cancel).toBeDisabled();
  await field.getByLabel('Field key').fill('altered');
  await field.getByRole('combobox', {name:'Type'}).selectOption('string');
  await field.getByLabel('Required in context').uncheck();
  await cards.last().getByLabel('Label', {exact:true}).fill('Keep this edit');
  await cards.last().getByLabel('Allowed values').click();
  await cards.last().getByLabel('New allowed value').fill('Pending');
  await cancel.click();
  await expect(cancel).toBeDisabled();
  await expect(field.getByLabel('Field key')).toHaveValue(original.fields[1].key);
  await expect(field.getByRole('combobox', {name:'Type'})).toHaveValue('number');
  await expect(cards.last().getByLabel('New allowed value')).toHaveValue('Pending');
  expect(JSON.parse(await source.inputValue()).fields).toEqual([
    original.fields[1], {...original.fields[2], label:'Keep this edit'}
  ]);
  expect(writes).toEqual([]);
});

test('Field cancellation clears pending options and discards just the newly added card', async ({page}) => {
  const {editor, version, cards, cancel, source, writes} = await openSchemas(page);
  await version.getByRole('button', {name:'Edit as new version'}).click();
  const original = await source.inputValue();
  const field = cards.first();
  await field.getByLabel('Allowed values').click();
  await field.getByLabel('New allowed value').fill('Unsubmitted');
  await field.getByRole('button', {name:'Cancel changes'}).click();
  await expect(field.getByLabel('New allowed value')).toHaveValue('');
  await expect(cancel).toBeDisabled();
  await editor.getByRole('button', {name:'Add field'}).click();
  await cards.last().getByLabel('Field key').fill('transient');
  await cards.last().getByRole('button', {name:'Cancel changes'}).click();
  await expect(cards).toHaveCount(3);
  await expect(source).toHaveValue(original);
  await expect(cancel).toBeDisabled();
  expect(writes).toEqual([]);
});

test('Cancel all restores deleted fields, the proposed version and invalid JSON without a write', async ({page}) => {
  const {editor, version, cards, cancel, source, writes} = await openSchemas(page);
  await version.getByRole('button', {name:'Edit as new version'}).click();
  const original = await source.inputValue();
  await expect(cancel).toBeDisabled();
  await cards.first().getByRole('button', {name:'Remove field'}).click();
  await editor.getByLabel('Version', {exact:true}).fill('42');
  await editor.getByText('Advanced JSON').click();
  await source.fill('{');
  await cancel.click();
  await expect(source).toHaveValue(original);
  await expect(cards).toHaveCount(3);
  await expect(editor.getByLabel('Version', {exact:true})).toHaveValue('2');
  await expect(cancel).toBeDisabled();
  expect(writes).toEqual([]);
});

test('Cancel starts from an empty new schema and then the last successful save', async ({page}) => {
  const {editor, cards, cancel, source, writes} = await openSchemas(page);
  await page.locator('#newSchema').click();
  const code = editor.getByLabel('Schema code');
  await code.fill('Temporary');
  await editor.getByRole('button', {name:'Add field'}).click();
  await cancel.click();
  await expect(code).toHaveValue('');
  await expect(cards).toHaveCount(0);
  expect(writes).toEqual([]);

  await code.fill('CANCEL_' + randomUUID().replaceAll('-', ''));
  await editor.getByRole('button', {name:'Add field'}).click();
  await editor.getByLabel('Field key').fill('category');
  await editor.getByLabel('Label', {exact:true}).fill('Category');
  const saved = await source.inputValue();
  await editor.getByRole('button', {name:'Save schema'}).click();
  await expect(cancel).toBeDisabled();
  await expect(page.locator('#message')).toHaveText('OK');
  await editor.getByLabel('Label', {exact:true}).fill('Another label');
  await cancel.click();
  await expect(source).toHaveValue(saved);
  expect(writes).toEqual(['POST']);
});
