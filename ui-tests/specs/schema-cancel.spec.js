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
