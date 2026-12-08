// Whether the banner «В приложение» may show in this browser, and what its buttons do (#591, ADR-0229). The state is set
// only in the browser, so one for the module never mixes server requests, and it outlives the page: a banner closed on
// one page does not come back on the next.
import { computed, onBeforeUnmount, onMounted, ref, shallowRef } from 'vue'
import { breakpoints } from '../../brand/tokens'
import {
  appBannerClosed,
  canAddToHomeScreen,
  rememberAppBannerClosed,
  touchQuery,
  type InstallPromptEvent,
  type InstallPromptWindow,
} from '../utils/app-banner'
import { draftStorage as browserStorage } from '../utils/comment-draft'
import { loadCookieConsent, useCookieConsent } from './useCookieConsent'
import { useMediaQuery } from './useMediaQuery'

/** The phone shell (the bottom bar is there) under a finger. */
export const appBannerQuery = `(max-width: ${breakpoints.md - 1}px) and ${touchQuery}`
/** The site is open as an installed app. */
export const installedQuery = '(display-mode: standalone), (display-mode: minimal-ui)'

const loaded = ref(false)
const closed = ref(false)
const byHand = ref(false)
const promptEvent = shallowRef<InstallPromptEvent | null>(null)
const prompting = ref(false)

function takePrompt(): void {
  promptEvent.value = (window as InstallPromptWindow).installPrompt ?? null
}

function dropPrompt(): void {
  delete (window as InstallPromptWindow).installPrompt
  promptEvent.value = null
}

function onInstalled(): void {
  dropPrompt()
  closed.value = true
}

function load(): void {
  takePrompt()
  if (loaded.value) return
  closed.value = appBannerClosed(browserStorage())
  // iOS names an opened Home Screen app itself; older versions do not match display-mode.
  const installed = (navigator as Navigator & { standalone?: boolean }).standalone === true
  byHand.value = !installed && canAddToHomeScreen(navigator.userAgent, navigator.maxTouchPoints)
  loaded.value = true
}

function close(): void {
  closed.value = true
  rememberAppBannerClosed(browserStorage())
}

/** Opens the browser's dialog. A refusal there closes the banner too: the person has answered. */
async function install(): Promise<void> {
  const event = promptEvent.value
  if (!event || prompting.value) return
  prompting.value = true
  try {
    await event.prompt()
    if ((await event.userChoice).outcome === 'dismissed') close()
  } catch {
    // The browser took the offer back; it will make a new one when it can.
  } finally {
    prompting.value = false
    // The event opens the dialog only once.
    dropPrompt()
  }
}

export function useAppBanner() {
  const phone = useMediaQuery(appBannerQuery)
  const installed = useMediaQuery(installedQuery)
  const consent = useCookieConsent()

  onMounted(() => {
    loadCookieConsent()
    load()
    window.addEventListener('installpromptready', takePrompt)
    window.addEventListener('appinstalled', onInstalled)
  })
  onBeforeUnmount(() => {
    window.removeEventListener('installpromptready', takePrompt)
    window.removeEventListener('appinstalled', onInstalled)
  })

  /** `prompt` — a button opens the browser's dialog; `by-hand` — the banner explains; null — no banner. */
  const way = computed<'prompt' | 'by-hand' | null>(() => {
    if (!loaded.value || closed.value || installed.value || !phone.value) return null
    // One banner at a time: the question about cookies goes first (ADR-0066).
    if (!consent.decided.value) return null
    if (promptEvent.value) return 'prompt'
    return byHand.value ? 'by-hand' : null
  })

  return { way, prompting, install, close }
}

/** Test hook: a new page load. */
export function resetAppBannerForTests(): void {
  loaded.value = false
  closed.value = false
  byHand.value = false
  prompting.value = false
  dropPrompt()
}
