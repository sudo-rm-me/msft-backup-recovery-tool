import { expect, test } from './fixtures.ts'

const pages = [
  ['/', 'Contoso (demo)'], ['/backups', 'Configuration backups'], ['/diff', /Compare|Drift|Diff/], ['/data', /Files|Data/],
  ['/restore', 'Restore'], ['/recycle-bin', /Recycle bin/i], ['/azure', /Azure/], ['/m365backup', /Microsoft 365 Backup/],
  ['/jobs', 'Jobs'], ['/schedules', 'Schedules'], ['/reports', 'Protection report'], ['/tenants', 'Tenants'], ['/audit', /Audit/], ['/settings', 'Settings'],
] as const

test('the demo tenant is selected', async ({ page }) => {
  await page.goto('/')
  await expect(page.getByRole('combobox', { name: 'Tenant' })).toContainText('Contoso (demo)')
})

for (const [path, heading] of pages) {
  test(`${path} loads`, async ({ page }) => {
    await page.goto(path)
    await expect(page.locator('main').getByText(heading).first()).toBeVisible()
  })
}
