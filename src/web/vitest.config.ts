import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

// Unit and component tests (src/**/*.test.ts[x]). Browser tests against the real API live in e2e/ and run with Playwright.
export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    include: ['src/**/*.test.{ts,tsx}'],
  },
})
