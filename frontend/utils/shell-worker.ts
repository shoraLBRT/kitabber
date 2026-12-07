// The offline part of the site's service worker (E17-03, spec.md §6, ADR-0209), served with the push part as /push-sw.js
// by server/routes/push-sw.js.ts. It keeps one thing, the offline page, and shows it when a page cannot be loaded. It
// answers only for the opening of pages, always from the network first, and stores none of the answers: no page, no /bff
// or /auth answer and nothing of a person is ever in its cache. Scripts, styles, pictures and calls go past it.
//
// A new worker does not take over open tabs (no skipWaiting, no claim): it waits until the tabs of the old one are
// closed, and only then removes the old offline page.
//
// The function is sent to the browser as its source (Function.prototype.toString), so it refers to nothing outside
// itself: everything it needs comes in as arguments.

/** The part of the worker's global scope the offline part uses; tests pass a fake. */
export interface ShellWorkerScope {
  registration: { navigationPreload?: { enable(): Promise<void> } }
  caches: Pick<CacheStorage, 'open' | 'keys' | 'delete'>
  addEventListener(type: string, listener: (event: never) => void): void
  fetch: (input: Request) => Promise<Response>
}

export interface ShellWorkerSettings {
  /** The address of the offline page. */
  page: string
  /** Names the content of the offline page: another one makes a new worker with a cache of its own. */
  version: string
}

interface ExtendableEventLike {
  waitUntil(promise: Promise<unknown>): void
}

interface FetchEventLike extends ExtendableEventLike {
  request: Request
  preloadResponse?: Promise<Response | undefined>
  respondWith(response: Promise<Response>): void
}

export function installShellWorker(scope: ShellWorkerScope, settings: ShellWorkerSettings): void {
  const prefix = 'offline-'
  const name = prefix + settings.version
  const network = scope.fetch.bind(scope)

  // Puts the offline page into the cache unless it is there; asked for without the person's cookies.
  async function keepPage(): Promise<void> {
    const cache = await scope.caches.open(name)
    if (await cache.match(settings.page)) return
    const response = await network(new Request(settings.page, { cache: 'reload', credentials: 'omit' }))
    if (response.ok) await cache.put(settings.page, response)
  }

  // Without storage or the page the worker still serves push; the page is tried again when the next one opens.
  const tryKeepPage = () => keepPage().catch(() => {})

  async function activate(): Promise<void> {
    const old = (await scope.caches.keys()).filter((key) => key.startsWith(prefix) && key !== name)
    await Promise.all(old.map((key) => scope.caches.delete(key)))
    // The request of a page starts while the worker wakes up, so the worker does not slow opening a page.
    await scope.registration.navigationPreload?.enable()
  }

  async function load(event: FetchEventLike): Promise<Response> {
    try {
      return (await event.preloadResponse) ?? (await network(event.request))
    } catch (error) {
      const cache = await scope.caches.open(name)
      const page = await cache.match(settings.page)
      if (page) return page
      throw error
    }
  }

  scope.addEventListener('install', (event: ExtendableEventLike) => event.waitUntil(tryKeepPage()))
  scope.addEventListener('activate', (event: ExtendableEventLike) =>
    event.waitUntil(activate().catch(() => {})),
  )
  scope.addEventListener('fetch', (event: FetchEventLike) => {
    if (event.request.mode !== 'navigate' || event.request.method !== 'GET') return
    const response = load(event)
    event.respondWith(response)
    // The browser may have cleared the storage.
    event.waitUntil(response.then(tryKeepPage, () => {}))
  })
}
