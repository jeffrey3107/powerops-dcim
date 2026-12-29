import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

declare const process: { env: Record<string, string | undefined> }

// scripts/isolated.sh changes these to run a second copy next to the normal one.
const api = process.env.POWEROPS_API ?? 'http://127.0.0.1:5080'
const port = Number(process.env.POWEROPS_WEB_PORT ?? 5173)

export default defineConfig({
  plugins: [react()],
  // The API is proxied so the browser sees one origin and no CORS policy is needed.
  server: { host: '127.0.0.1', port, strictPort: true, proxy: { '/api': api, '/hubs': { target: api, ws: true } } },
  test: { environment: 'jsdom', globals: true, setupFiles: './src/test/setup.ts' },
})
