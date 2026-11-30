import { fileURLToPath, URL } from 'node:url'
import vue from '@vitejs/plugin-vue'
import { defineConfig, searchForWorkspaceRoot, type ProxyOptions } from 'vite'
import { adminCsp } from './csp.ts'

// The panel calls the API and the provider's discovery and token endpoints on its own origin (ADR-0170): on the stand
// Caddy forwards these paths to the API, here the dev server and `vite preview` do — to the local API (the Development
// host, http://localhost:5103) or, in the e2e run, to the fake provider and API (ADMIN_API_PROXY).
export const proxiedPaths = ['/api', '/.well-known/openid-configuration', '/connect/token', '/connect/revoke']
const target = process.env.ADMIN_API_PROXY ?? 'http://localhost:5103'
const proxy: Record<string, ProxyOptions> = Object.fromEntries(
  proxiedPaths.map((path) => [path, { target, changeOrigin: true }]),
)

export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  // brand/ (ADR-0011) lies outside the app; let the dev server read it.
  server: {
    port: 5173,
    strictPort: true,
    proxy,
    fs: {
      allow: [searchForWorkspaceRoot(process.cwd()), fileURLToPath(new URL('../brand', import.meta.url))],
    },
  },
  // The policy of the stand (nginx.conf) for the production build the e2e run opens (#497, ADR-0141).
  preview: { headers: { 'Content-Security-Policy': adminCsp }, proxy },
})
