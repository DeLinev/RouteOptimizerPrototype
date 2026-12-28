import { defineConfig } from '@playwright/test'

import { existsSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const env = fileURLToPath(new URL('../.env', import.meta.url))
if (existsSync(env)) process.loadEnvFile(env)

export default defineConfig({
  testDir: './tests',
  use: {
    baseURL: process.env.BASE_URL || 'http://localhost:18081',
    channel: process.env.BROWSER_CHANNEL || 'msedge',
  },
})
