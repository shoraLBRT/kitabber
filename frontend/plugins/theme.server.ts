// The theme is on the page before its first paint (E02-08, ADR-0210). Signed in, the server knows the account's choice
// (server/utils/account-theme.ts) and renders it: data-theme on <html>, the switch, the colour of the status bar. A
// guest's choice is only in the browser, so an inline script in the head applies it; the same when the account's choice
// could not be read. Runs after plugins/api.ts (plugins go in the order of their names).
import { ownPreferences } from '~/api/preferences'
import { themeKey, type ThemeChoice } from '~/composables/useTheme'
import { themeScript } from '~/utils/theme-script'

export default defineNuxtPlugin(async (nuxtApp) => {
  const readTheme = useRequestEvent()?.context.readTheme
  const rendered = useRenderedTheme()
  const { $api } = useNuxtApp()
  const theme = (await readTheme?.(async () => (await ownPreferences($api))?.general.theme)) ?? null
  rendered.value = theme
  nuxtApp.vueApp.provide(themeKey, ref<ThemeChoice>(theme ?? 'system'))
  nuxtApp.runWithContext(() => {
    if (theme === null) useHead({ script: [{ innerHTML: themeScript, tagPriority: 'critical' }] })
    else if (theme !== 'system') useHead({ htmlAttrs: { 'data-theme': theme } })
  })
})
