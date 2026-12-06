// Browser push (E12-06, FR-NOTIFY, ADR-0200, docs/ui/notifications.md): the public VAPID key, saving and removing the
// subscription of this browser, and what a push shows. The API calls with the person's token are made by the site's
// server (server/routes/bff/push, ADR-0018); the browser calls the site. A push carries only the id of the notification:
// the service worker (public/push-sw.js) asks /bff/push/notifications/<id> for the text and the address, built here by
// the same rules as the feed's row, so the push service sees no content.
import type { ApiClient } from './client'
import { actionText, actorName, notificationLink, type Notification } from './notifications'
import { outcome, type RegistrationOutcome } from './registration'
import { t } from '../i18n'

export type PushOutcome = RegistrationOutcome

/** A browser's subscription, as `PushSubscription.toJSON()` gives it. */
export interface PushSubscriptionJson {
  endpoint?: string
  expirationTime?: number | null
  keys?: Record<string, string>
}

/** What a push shows and where it leads: a path of the site. */
export interface PushView {
  title: string
  body: string
  url: string
}

/** The API calls with the person's token: the site's server makes them. */
export function ownPush(client: ApiClient) {
  return {
    key: () => outcome(() => client.GET('/api/v1/notifications/push/key')),
    subscribe: (subscription: PushSubscriptionJson) =>
      outcome(() =>
        client.POST('/api/v1/notifications/me/push-subscriptions', {
          body: {
            endpoint: subscription.endpoint ?? null,
            keys: { p256dh: subscription.keys?.p256dh ?? null, auth: subscription.keys?.auth ?? null },
          },
        }),
      ),
    unsubscribe: (endpoint: string) =>
      outcome(() =>
        client.POST('/api/v1/notifications/me/push-subscriptions/remove', { body: { endpoint } }),
      ),
    notification: (id: string) =>
      outcome(() => client.GET('/api/v1/notifications/me/{id}', { params: { path: { id } } })),
  }
}

/** The calls of the browser, through the site's own server. */
export interface PushApi {
  key(): Promise<string | null>
  subscribe(subscription: PushSubscriptionJson): Promise<boolean>
  unsubscribe(endpoint: string): Promise<boolean>
}

export function pushApi(): PushApi {
  return {
    key: async () => {
      try {
        const body = await $fetch<{ publicKey?: unknown }>('/bff/push/key')
        return typeof body?.publicKey === 'string' && body.publicKey !== '' ? body.publicKey : null
      } catch {
        return null
      }
    },
    subscribe: (subscription) => post('/bff/push/subscribe', subscription as Record<string, unknown>),
    unsubscribe: (endpoint) => post('/bff/push/unsubscribe', { endpoint }),
  }
}

async function post(path: string, body: Record<string, unknown>): Promise<boolean> {
  try {
    const response = await $fetch.raw(path, { method: 'POST', body, ignoreResponseError: true })
    return response.status === 204
  } catch {
    return false
  }
}

/** The page a push opens: the row's address, or the feed of notifications when the row leads nowhere. */
export function pushUrl(notification: Notification): string {
  return notificationLink(notification) ?? '/notifications'
}

/** What a push of one notification shows: who acted and what they did, as the feed's row says it. */
export function pushView(notification: Notification): PushView {
  return { title: actorName(notification), body: actionText(notification), url: pushUrl(notification) }
}

/** What a push shows when its notification cannot be read (signed out, another account, the site down). */
export function fallbackPushView(): PushView {
  return { title: t('notifications.push.fallback'), body: '', url: '/notifications' }
}

/** The public key as the bytes `pushManager.subscribe` takes. */
export function keyBytes(base64url: string): Uint8Array<ArrayBuffer> {
  const base64 = base64url.replace(/-/g, '+').replace(/_/g, '/')
  const binary = atob(base64 + '='.repeat((4 - (base64.length % 4)) % 4))
  const bytes = new Uint8Array(new ArrayBuffer(binary.length))
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}
