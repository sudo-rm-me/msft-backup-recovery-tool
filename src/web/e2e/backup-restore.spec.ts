import { expect, test } from './fixtures.ts'

test('back up, then plan a restore that finds nothing to change', async ({ page }) => {
  await page.goto('/backups')
  await page.getByRole('button', { name: 'Back up now' }).click()
  await page.getByRole('dialog').getByPlaceholder('Before Q3 policy rollout').fill('e2e baseline')
  await page.getByRole('button', { name: 'Start backup' }).click()

  // The backup opens its job page, which follows the job until it ends.
  await expect(page).toHaveURL(/\/jobs\//)
  await expect(page.locator('main').getByText('Succeeded', { exact: true })).toBeVisible({ timeout: 60_000 })

  await page.goto('/backups')
  await expect(page.getByRole('cell', { name: 'e2e baseline' })).toBeVisible()

  await page.goto('/restore')
  await expect(page.getByRole('combobox').filter({ hasText: /items\)/ }).first()).toBeVisible()
  await page.getByRole('button', { name: 'Build plan' }).click()

  await expect(page).toHaveURL(/\/restore\/plans\//)
  await expect(page.getByText('Everything already matches the snapshot. Nothing to restore.')).toBeVisible({ timeout: 60_000 })
  await expect(page.getByRole('button', { name: 'Apply 0 changes' })).toBeVisible()
})

test('retention settings are saved', async ({ page }) => {
  await page.goto('/backups')
  const days = page.getByRole('spinbutton', { name: 'Keep config snapshots (days)' })
  await days.fill('45')
  await days.blur()
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled()

  await page.reload()
  await expect(page.getByRole('spinbutton', { name: 'Keep config snapshots (days)' })).toHaveValue('45')
})
