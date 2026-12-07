// Browser push of this browser (E12-06, FR-NOTIFY, ADR-0200, docs/ui/notifications.md): whether it can take push, and
// turning it on and off. Nothing is asked of the browser until the person presses «Включить»: only then the permission
// is requested and the subscription made with the site's public key and saved for the signed-in account. The service
// worker /push-sw.js is there already: every page registers it for the offline page, which asks for nothing (ADR-0209).
// «Выключить» removes the subscription on the site and in the browser. States: `hidden` (the browser has no push, or
// push is off on the site), `loading`, `off`, `on`, `denied` (the person refused notifications in the browser). The
// browser and the calls come in as arguments, so the logic is tested without either.
import { ref } from 'vue'
import { registerServiceWorker, serviceWorkerPath } from '../utils/service-worker'
import { keyBytes, type PushApi, type PushSubscriptionJson } from '../api/push'

export type PushState = 'hidden' | 'loading' | 'off' | 'on' | 'denied'

/** The part of the browser push needs; tests pass a fake. */
export interface PushBrowser {
  permission(): NotificationPermission
  requestPermission(): Promise<NotificationPermission>
  /** The subscription this browser already has for the site, if any. */
  current(): Promise<{ endpoint: string; unsubscribe(): Promise<boolean> } | null>
  /** Registers the service worker and subscribes with the key. */
  subscribe(key: Uint8Array<ArrayBuffer>): Promise<{
    endpoint: string
    toJSON(): PushSubscriptionJson
    unsubscribe(): Promise<boolean>
  }>
}

/** The real browser, or `null` when it has no service workers, push or notifications. */
export function browserPush(): PushBrowser | null {
  if (
    typeof window === 'undefined' ||
    !('serviceWorker' in navigator) ||
    !('PushManager' in window) ||
    !('Notification' in window)
  )
    return null
  return {
    permission: () => Notification.permission,
    requestPermission: () => Notification.requestPermission(),
    current: async () => {
      const registration = await navigator.serviceWorker.getRegistration(serviceWorkerPath)
      return (await registration?.pushManager.getSubscription()) ?? null
    },
    subscribe: async (key) => {
      await registerServiceWorker(navigator.serviceWorker)
      const registration = await navigator.serviceWorker.ready
      return registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key })
    },
  }
}

export function usePushSubscription(api: PushApi, browser: PushBrowser | null) {
  const state = ref<PushState>('loading')
  const busy = ref(false)
  let key: string | null = null

  async function load(): Promise<void> {
    if (!browser) {
      state.value = 'hidden'
      return
    }
    key = await api.key()
    if (!key) {
      state.value = 'hidden'
      return
    }
    if (browser.permission() === 'denied') {
      state.value = 'denied'
      return
    }
    try {
      state.value = (await browser.current()) ? 'on' : 'off'
    } catch {
      state.value = 'off'
    }
  }

  /** «Включить»: asks the browser, subscribes and saves; `false` when it failed for a reason other than a refusal. */
  async function enable(): Promise<boolean> {
    if (!browser || !key || busy.value) return true
    busy.value = true
    try {
      const permission = await browser.requestPermission()
      if (permission !== 'granted') {
        state.value = permission === 'denied' ? 'denied' : 'off'
        return true
      }
      const subscription = await browser.subscribe(keyBytes(key))
      if (await api.subscribe(subscription.toJSON())) {
        state.value = 'on'
        return true
      }
      // The site did not save it: the browser keeps no subscription that would never get a push.
      await subscription.unsubscribe().catch(() => false)
      return false
    } catch {
      return false
    } finally {
      busy.value = false
    }
  }

  /** «Выключить»: removes the subscription on the site, then in the browser; `false` when the site refused. */
  async function disable(): Promise<boolean> {
    if (!browser || busy.value) return true
    busy.value = true
    try {
      const subscription = await browser.current()
      if (subscription) {
        if (!(await api.unsubscribe(subscription.endpoint))) return false
        await subscription.unsubscribe().catch(() => false)
      }
      state.value = 'off'
      return true
    } catch {
      return false
    } finally {
      busy.value = false
    }
  }

  return { state, busy, load, enable, disable }
}
