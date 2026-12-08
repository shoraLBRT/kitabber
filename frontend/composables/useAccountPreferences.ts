// The account's settings in this browser (E04-08, ADR-0070). Signed in, the site reads them once when it starts and
// applies them — so a choice made on another device holds here too — and every new theme choice, from the left menu
// or from «Основные», and every new reading font and size (E02-09, ADR-0230) is saved to the account. A failed save shows a toast and the previous choice comes back.
import { ref } from 'vue'
import type { GeneralChange, Preferences, PreferencesApi } from '../api/preferences'
import { applyReading, readingOf, saveReadingWith } from './useReading'
import { adoptAccountTheme, saveThemeWith, type ThemeChoice } from './useTheme'
import { adoptAutoplaySetting } from './useVideoAutoplay'
import { useToast } from './useToast'
import { t } from '../i18n'

type LoadState = 'idle' | 'loading' | 'loaded' | 'error'

const state = ref<LoadState>('idle')
let source: PreferencesApi | null = null

async function load(): Promise<Preferences | null> {
  if (!source) return null
  state.value = 'loading'
  const preferences = await source.load()
  state.value = preferences ? 'loaded' : 'error'
  if (preferences) {
    adoptAccountTheme(preferences.general.theme as ThemeChoice)
    applyReading(readingOf(preferences.general))
  }
  // The video autoplay of the feeds (ADR-0137): unknown settings play nothing by themselves.
  adoptAutoplaySetting(preferences ? preferences.feeds.autoplayVideo : false)
  return preferences
}

/** Connects the signed-in account: reads its settings and saves new choices to it. */
export function connectAccountPreferences(api: PreferencesApi): Promise<Preferences | null> {
  source = api
  // Only what changed is sent: the settings left out keep their saved values.
  const save = async (change: GeneralChange) => {
    const saved = await api.saveGeneral(change)
    if (!saved) useToast().show(t('settings.saveFailed'), { tone: 'error' })
    return saved
  }
  saveThemeWith((theme) => save({ theme }))
  saveReadingWith(save)
  return load()
}

/** Whether the account's settings are read: the settings sections show a skeleton, then the choice or an error. */
export function useAccountPreferences() {
  return {
    state,
    /** Reads them again, after a failure. */
    retry: load,
  }
}

/** Test hook: forget the connection between tests. */
export function resetAccountPreferencesForTests(): void {
  source = null
  state.value = 'idle'
  saveThemeWith(null)
  saveReadingWith(null)
}
