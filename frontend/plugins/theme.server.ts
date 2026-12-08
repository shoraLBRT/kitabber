// The theme is on the page before its first paint (E02-08, ADR-0210). Signed in, the server knows the account's choice
// (server/utils/account-appearance.ts) and renders it: data-theme on <html>, the switch, the colour of the status bar. A
// guest's choice is only in the browser, so an inline script in the head applies it; the same when the account's choice
// could not be read. The reading font and size of the account are rendered the same way (E02-09, ADR-0230); a guest has
// the defaults. Runs after plugins/api.ts (plugins go in the order of their names).
import { ownPreferences } from '~/api/preferences'
import { readingAttributes, readingOf } from '~/composables/useReading'
import { themeKey, type ThemeChoice } from '~/composables/useTheme'
import { themeScript } from '~/utils/theme-script'

export default defineNuxtPlugin(async (nuxtApp) => {
  const readAppearance = useRequestEvent()?.context.readAppearance
  const rendered = useRenderedTheme()
  const { $api } = useNuxtApp()
  const renderedReading = useRenderedReading()
  const appearance = (await readAppearance?.(async () => (await ownPreferences($api))?.general)) ?? null
  const theme = appearance?.theme ?? null
  rendered.value = theme
  const reading = appearance ? readingOf(appearance) : null
  renderedReading.value = reading
  nuxtApp.vueApp.provide(themeKey, ref<ThemeChoice>(theme ?? 'system'))
  nuxtApp.runWithContext(() => {
    if (theme === null) useHead({ script: [{ innerHTML: themeScript, tagPriority: 'critical' }] })
    else if (theme !== 'system') useHead({ htmlAttrs: { 'data-theme': theme } })
    if (reading) useHead({ htmlAttrs: readingAttributes(reading) })
  })
})
