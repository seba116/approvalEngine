async function choose(page, label, name) {
  const search = page.getByRole('combobox', {name: label, exact: true});
  await search.fill(name.toLowerCase());
  await page.getByRole('listbox', {name: label, exact: true})
    .getByRole('option', {name, exact: true}).click();
}

async function pickSigner(page, name) {
  await choose(page, 'Signer', name);
}

async function pickSigners(page, ...names) {
  for (const name of names) await choose(page, 'Signers', name);
  await page.getByRole('combobox', {name: 'Signers', exact: true}).press('Escape');
}

module.exports = {pickSigner, pickSigners};
