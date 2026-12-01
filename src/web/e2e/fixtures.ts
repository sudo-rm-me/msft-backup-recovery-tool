import { test as base, expect } from '@playwright/test'

// Fails any test whose page throws an uncaught error, logs a console error or gets a server error.
export const test = base.extend<{ pageErrors: string[] }>({
  pageErrors: [async ({ page }, use) => {
    const errors: string[] = []
    page.on('pageerror', (e) => errors.push(e.message))
    // Failed requests are reported with their URL (the console message alone doesn't say which one).
    page.on('response', (r) => { if (r.status() >= 500) errors.push(`${r.status()} ${r.request().method()} ${r.url()}`) })
    page.on('console', (m) => { if (m.type() === 'error' && !m.text().startsWith('Failed to load resource')) errors.push(m.text()) })
    await use(errors)
    expect(errors, 'errors in the browser console').toEqual([])
  }, { auto: true }],
})
export { expect }
