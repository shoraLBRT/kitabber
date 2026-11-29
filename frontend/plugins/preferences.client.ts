// Signed in, the account's settings follow the person to this device (E04-08, ADR-0070): read once when the site
// starts, and new choices saved to the account (composables/useAccountPreferences.ts). A guest keeps the browser's.
// The read starts once hydration is over: the server rendered the page before the settings were known, and an answer
// arriving during hydration would change the theme switch and the «Основные» section under Vue's feet.
import { preferencesApi } from '~/api/preferences'
import { connectAccountPreferences } from '~/composables/useAccountPreferences'
import { adoptAutoplaySetting } from '~/composables/useVideoAutoplay'

export default defineNuxtPlugin((nuxtApp) => {
  // A guest's feeds play their videos by themselves; a signed-in person's follow the account (ADR-0137).
  if (!useAccount().value.signedIn) {
    adoptAutoplaySetting(true)
    return
  }
  let started = false
  const start = () => {
    if (started) return
    started = true
    void connectAccountPreferences(preferencesApi())
  }
  if (!nuxtApp.isHydrating) start()
  else nuxtApp.hook('app:suspense:resolve', start)
})
