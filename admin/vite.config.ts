import { fileURLToPath, URL } from 'node:url'
import vue from '@vitejs/plugin-vue'
import { defineConfig, searchForWorkspaceRoot } from 'vite'
import { adminCsp } from './csp.ts'

export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  // brand/ (ADR-0011) lies outside the app; let the dev server read it.
  server: {
    fs: {
      allow: [searchForWorkspaceRoot(process.cwd()), fileURLToPath(new URL('../brand', import.meta.url))],
    },
  },
  // The policy of the stand (nginx.conf) for the production build the e2e run opens (#497, ADR-0141).
  preview: { headers: { 'Content-Security-Policy': adminCsp } },
})
