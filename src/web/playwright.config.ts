import { defineConfig, devices } from '@playwright/test'
import { mkdtempSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

// Browser tests against the real API in Development + demo mode: a simulated "Contoso (demo)" tenant, SQLite and local
// storage in a fresh temporary folder, so every run starts empty and never touches a developer's own data.
const port = 5199
const dataDir = process.env.MBR_E2E_DATA ?? mkdtempSync(join(tmpdir(), 'mbr-e2e-'))
process.env.MBR_E2E_DATA = dataDir // the config is loaded again in each worker; keep one folder

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: false,
  workers: 1, // one shared server and tenant
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['github'], ['html', { open: 'never' }]] : 'list',
  use: { baseURL: `http://localhost:${port}`, trace: 'retain-on-failure' },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: {
    // The API serves the built console from wwwroot, so build it first.
    command: `npm run build && dotnet run --project ../Mbr.Api --no-launch-profile -- --urls http://localhost:${port} --Mbr:Demo:Enabled=true --Mbr:DataDirectory="${dataDir}"`,
    env: { ASPNETCORE_ENVIRONMENT: 'Development' },
    url: `http://localhost:${port}/healthz`,
    timeout: 240_000,
    reuseExistingServer: false,
  },
})
