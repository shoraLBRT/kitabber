// Registers the site's service worker for everyone (E17-03, ADR-0209), so the site answers without the network. It asks
// for no permission: push stays off until «Включить» (ADR-0200). Not in `nuxt dev`, where a worker left on localhost
// would answer for a stopped server. Nothing here replaces a worker under an open tab: a new one waits until the tabs
// of the old are closed (utils/shell-worker.ts).
import { registerServiceWorker } from '~/utils/service-worker'

export default defineNuxtPlugin((nuxtApp) => {
  if (import.meta.dev || !('serviceWorker' in navigator)) return
  nuxtApp.hook('app:mounted', () => {
    // A browser that refuses (a private window, blocked storage) only stays without the offline page.
    registerServiceWorker(navigator.serviceWorker).catch(() => {})
  })
})
