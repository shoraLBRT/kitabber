// The service worker of browser push (E12-06, FR-NOTIFY, ADR-0200), served as /push-sw.js by
// server/routes/push-sw.js.ts together with the offline page's part (utils/shell-worker.ts, ADR-0209): a scope has one
// service worker. This part does nothing but push: no cache, no fetch handler. A push carries only the id of the
// notification; the worker asks the site (/bff/push/notifications/<id>, with the person's session) for the title, the
// text and the address, and shows them. Signed out, another account or the site down: «Новое уведомление» that opens
// the feed. A click opens the address — a tab already there is focused instead. Only a path of the site is opened.
//
// The function is sent to the browser as its source (Function.prototype.toString), so it refers to nothing outside
// itself: everything it needs comes in as arguments.

/** The part of the worker's global scope the push worker uses; tests pass a fake. */
export interface PushWorkerScope {
  location: { origin: string }
  registration: { showNotification(title: string, options?: NotificationOptions): Promise<void> }
  clients: {
    matchAll(options?: {
      type?: 'window'
      includeUncontrolled?: boolean
    }): Promise<readonly { url: string; focus(): Promise<unknown> }[]>
    openWindow(url: string): Promise<unknown>
  }
  addEventListener(type: string, listener: (event: never) => void): void
  fetch: (input: string, init?: RequestInit) => Promise<Response>
}

/** The texts of the worker; it cannot read the site's dictionary. */
export interface PushWorkerTexts {
  fallback: string
}

interface PushEventLike {
  data?: { json(): unknown } | null
  waitUntil(promise: Promise<unknown>): void
}

interface NotificationClickLike {
  notification: { data?: { url?: unknown } | null; close(): void }
  waitUntil(promise: Promise<unknown>): void
}

export function installPushWorker(scope: PushWorkerScope, texts: PushWorkerTexts): void {
  const feed = '/notifications'
  // The site's own route of the worker (/bff/push), not the API: the worker's fetch, bound to its scope.
  const site = scope.fetch.bind(scope)

  // A path of the site, never another site or a protocol-relative address.
  function safePath(url: unknown): string {
    return typeof url === 'string' && /^\/(?![/\\])/.test(url) ? url : feed
  }

  function idOf(event: PushEventLike): string | null {
    try {
      const data = event.data?.json() as { id?: unknown } | undefined
      return typeof data?.id === 'string' && /^[0-9a-f-]{36}$/i.test(data.id) ? data.id : null
    } catch {
      return null
    }
  }

  async function viewOf(id: string | null): Promise<{ title: string; body: string; url: string }> {
    const fallback = { title: texts.fallback, body: '', url: feed }
    if (!id) return fallback
    try {
      const response = await site(`/bff/push/notifications/${id}`, { credentials: 'same-origin' })
      if (!response.ok) return fallback
      const view = (await response.json()) as { title?: unknown; body?: unknown; url?: unknown }
      return {
        title: typeof view.title === 'string' && view.title !== '' ? view.title : texts.fallback,
        body: typeof view.body === 'string' ? view.body : '',
        url: safePath(view.url),
      }
    } catch {
      return fallback
    }
  }

  async function show(event: PushEventLike): Promise<void> {
    const id = idOf(event)
    const view = await viewOf(id)
    await scope.registration.showNotification(view.title, {
      body: view.body,
      tag: id ?? 'notification',
      data: { url: view.url },
    })
  }

  async function open(url: unknown): Promise<void> {
    const target = new URL(safePath(url), scope.location.origin).href
    const windows = await scope.clients.matchAll({ type: 'window', includeUncontrolled: true })
    const there = windows.find((w) => w.url === target)
    if (there) {
      await there.focus()
      return
    }
    await scope.clients.openWindow(target)
  }

  scope.addEventListener('push', (event: PushEventLike) => event.waitUntil(show(event)))
  scope.addEventListener('notificationclick', (event: NotificationClickLike) => {
    event.notification.close()
    event.waitUntil(open(event.notification.data?.url))
  })
}
