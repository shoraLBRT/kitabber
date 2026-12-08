// The rules of the banner «В приложение» (#591, spec §5, ADR-0229): which way of installing the browser has, and for how
// long a closed banner stays away. Only the moment of closing is kept, in this browser's localStorage, like the theme.

export const appBannerKey = 'app-banner.closed'
/** A closed banner comes back after this many days. */
export const appBannerDays = 90

/** Chromium's event: the site can be installed, and `prompt()` opens the browser's own dialog, once. */
export interface InstallPromptEvent extends Event {
  prompt: () => Promise<unknown>
  readonly userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>
}

/** Where the script below leaves the event for the app. */
export type InstallPromptWindow = Window & { installPrompt?: InstallPromptEvent }

/** A finger, not a mouse: a narrow window on a computer keeps the browser's own way of installing. */
export const touchQuery = '(pointer: coarse)'

// Chromium fires the event once per page, perhaps before the app has started: this script waits for it in the head of
// every page (nuxt.config.ts; the page's nonce allows it). preventDefault() keeps the browser's own bar from showing
// beside ours.
export const installPromptScript = `addEventListener('beforeinstallprompt', (event) => {
  if (!matchMedia('${touchQuery}').matches) return
  event.preventDefault()
  window.installPrompt = event
  dispatchEvent(new Event('installpromptready'))
})`

// Browsers inside other apps have no «На экран „Домой“»: most do not name Safari at all, these do or may.
const insideAnotherApp = /FBAN|FBAV|Instagram|Line\/|Telegram|GSA\/|VKClient|Snapchat|Pinterest|TikTok/i

/**
 * Whether the person can add the site to the Home Screen by hand: a browser of iOS or iPadOS (an iPad calls itself a Mac,
 * but a Mac has no touch screen).
 */
export function canAddToHomeScreen(userAgent: string, maxTouchPoints: number): boolean {
  const ios = /iPhone|iPad|iPod/.test(userAgent) || (/Macintosh/.test(userAgent) && maxTouchPoints > 1)
  return ios && /Safari\//.test(userAgent) && !insideAnotherApp.test(userAgent)
}

/** Closed here less than `appBannerDays` ago. A clock set back does not keep the banner away for good. */
export function appBannerClosed(storage: Storage | undefined, now = Date.now()): boolean {
  try {
    const kept = storage?.getItem(appBannerKey)
    if (!kept) return false
    return Math.abs(now - Number(kept)) < appBannerDays * 24 * 60 * 60 * 1000
  } catch {
    return false
  }
}

export function rememberAppBannerClosed(storage: Storage | undefined, now = Date.now()): void {
  try {
    storage?.setItem(appBannerKey, String(now))
  } catch {
    // Without storage the banner stays closed until the page is loaded again.
  }
}
