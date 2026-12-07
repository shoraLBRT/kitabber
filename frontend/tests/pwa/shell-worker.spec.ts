// @vitest-environment node
// E17-03 (#198, ADR-0209): the offline part of the service worker. Pages come from the network and are never stored; the
// offline page is the only thing kept; a new worker waits for the tabs of the old one; push does not depend on it.
import { describe, expect, it, vi } from 'vitest'
import { installPushWorker } from '../../utils/push-worker'
import { registerServiceWorker } from '../../utils/service-worker'
import { installShellWorker } from '../../utils/shell-worker'

const page = '/offline.html'
const origin = 'https://site.example.test'

/** The browser's storage of caches, shared by the workers of one test. */
function fakeCaches(broken = false) {
  const stored = new Map<string, Map<string, Response>>()
  return {
    stored,
    open: async (name: string) => {
      if (broken) throw new Error('storage is blocked')
      if (!stored.has(name)) stored.set(name, new Map())
      const entries = stored.get(name)!
      return {
        match: async (key: string) => entries.get(key)?.clone(),
        put: async (key: string, response: Response) => void entries.set(key, response),
      } as unknown as Cache
    },
    keys: async () => [...stored.keys()],
    delete: async (name: string) => stored.delete(name),
  }
}

function startWorker(version = 'one', caches = fakeCaches()) {
  const listeners = new Map<string, ((event: never) => void)[]>()
  const site = {
    online: true,
    answer: (path: string) => new Response(path === page ? `offline ${version}` : `page ${path}`),
  }
  const scope = {
    location: { origin },
    registration: {
      showNotification: vi.fn(async () => {}),
      navigationPreload: { enable: vi.fn(async () => {}) },
    },
    clients: { matchAll: vi.fn(async () => []), openWindow: vi.fn(async () => null), claim: vi.fn() },
    skipWaiting: vi.fn(),
    caches,
    addEventListener: (type: string, listener: (event: never) => void) =>
      listeners.set(type, [...(listeners.get(type) ?? []), listener]),
    fetch: vi.fn(async (input: Request | string) => {
      if (!site.online) throw new TypeError('Failed to fetch')
      return site.answer(new URL(typeof input === 'string' ? input : input.url, origin).pathname)
    }),
  }
  // As server/routes/push-sw.js.ts sends them: from their source alone, so a name from outside would fail here.
  vi.stubGlobal('Request', SiteRequest)
  for (const [install, settings] of [
    [installPushWorker, { fallback: 'Новое уведомление' }],
    [installShellWorker, { page, version }],
  ] as const)
    new Function('self', 'settings', `(${install.toString()})(self, settings)`)(scope, settings)

  /** Fires an event; the answer of the worker, or undefined when it left the request to the browser. */
  async function fire(type: string, event: object = {}): Promise<Response | undefined> {
    const pending: Promise<unknown>[] = []
    let answer: Promise<Response> | undefined
    for (const listener of listeners.get(type) ?? [])
      listener({
        ...event,
        waitUntil: (promise: Promise<unknown>) => pending.push(promise),
        respondWith: (response: Promise<Response>) => (answer = response),
      } as never)
    await Promise.all(pending)
    return answer
  }
  const open = (path: string, more: object = {}) =>
    fire('fetch', { request: { url: origin + path, mode: 'navigate', method: 'GET' }, ...more })
  return { scope, site, caches, fire, open }
}

/** A worker's Request takes a path of its site. */
class SiteRequest extends Request {
  constructor(input: string, init?: RequestInit) {
    super(new URL(input, origin), init)
  }
}

describe('the offline part of the service worker', () => {
  it('shows the offline page when a page cannot be loaded, and the page itself otherwise', async () => {
    const { site, fire, open, scope } = startWorker()
    await fire('install')
    const asked = scope.fetch.mock.calls[0]![0] as Request
    expect([new URL(asked.url).pathname, asked.credentials, asked.cache]).toEqual([page, 'omit', 'reload'])

    expect(await (await open('/new'))!.text()).toBe('page /new')
    site.online = false
    expect(await (await open('/new'))!.text()).toBe('offline one')
    expect(await (await open('/notifications'))!.text()).toBe('offline one')
  })

  it('stores only the offline page: no pages, no answers of /bff and /auth', async () => {
    const { fire, open, caches } = startWorker()
    await fire('install')
    for (const path of ['/', '/notifications', '/messages', '/auth/sign-in', '/bff/drafts']) await open(path)

    expect([...caches.stored.keys()]).toEqual(['offline-one'])
    expect([...caches.stored.get('offline-one')!.keys()]).toEqual([page])
  })

  it('leaves everything but the opening of pages to the browser', async () => {
    const { site, fire, scope } = startWorker()
    await fire('install')
    scope.fetch.mockClear()
    site.online = false
    for (const request of [
      { url: `${origin}/_nuxt/entry.js`, mode: 'no-cors', method: 'GET' },
      { url: `${origin}/bff/notifications`, mode: 'cors', method: 'GET' },
      { url: `${origin}/auth/sign-out`, mode: 'navigate', method: 'POST' },
    ])
      expect(await fire('fetch', { request })).toBeUndefined()
    expect(scope.fetch).not.toHaveBeenCalled()
  })

  it('takes the request the browser started while the worker was waking up', async () => {
    const { fire, open, scope } = startWorker()
    await fire('install')
    await fire('activate')
    expect(scope.registration.navigationPreload.enable).toHaveBeenCalledOnce()
    scope.fetch.mockClear()

    const answer = await open('/new', { preloadResponse: Promise.resolve(new Response('preloaded')) })
    expect(await answer!.text()).toBe('preloaded')
    expect(scope.fetch).not.toHaveBeenCalled()
    const failed = Promise.reject(new TypeError('Failed to fetch'))
    expect(await (await open('/new', { preloadResponse: failed }))!.text()).toBe('offline one')
  })

  it('does not take over open tabs: the old page stays until the new worker is let in', async () => {
    const caches = fakeCaches()
    const old = startWorker('one', caches)
    await old.fire('install')
    await old.fire('activate')
    caches.stored.set('someone-else', new Map())

    const next = startWorker('two', caches)
    await next.fire('install')
    expect(next.scope.skipWaiting).not.toHaveBeenCalled()
    old.site.online = false
    expect(await (await old.open('/'))!.text()).toBe('offline one')

    await next.fire('activate')
    expect(next.scope.clients.claim).not.toHaveBeenCalled()
    expect([...caches.stored.keys()].sort()).toEqual(['offline-two', 'someone-else'])
    next.site.online = false
    expect(await (await next.open('/'))!.text()).toBe('offline two')
  })

  it('tries again when the offline page was not kept or the browser cleared it', async () => {
    const { site, fire, open, caches } = startWorker()
    site.online = false
    await fire('install')
    expect(await open('/').catch((error: Error) => error.message)).toBe('Failed to fetch')

    site.online = true
    await open('/')
    expect(caches.stored.get('offline-one')!.has(page)).toBe(true)
    caches.stored.clear()
    await open('/')
    site.online = false
    expect(await (await open('/'))!.text()).toBe('offline one')
  })

  it('keeps an error of the site out of the cache', async () => {
    const { site, fire, caches } = startWorker()
    site.answer = () => new Response('', { status: 502 })
    await fire('install')
    expect(caches.stored.get('offline-one')!.size).toBe(0)
  })

  it('leaves push and the pages working when the browser blocks the storage', async () => {
    const { fire, open, scope } = startWorker('one', fakeCaches(true))
    await fire('install')
    await fire('activate')
    expect(await (await open('/'))!.text()).toBe('page /')
    await fire('push', { data: null })
    expect(scope.registration.showNotification).toHaveBeenCalledWith('Новое уведомление', expect.anything())
  })
})

describe('the registration', () => {
  it('keeps the address and the scope of the push worker, which the subscriptions belong to', async () => {
    const register = vi.fn(async () => ({}) as ServiceWorkerRegistration)
    await registerServiceWorker({ register })
    expect(register).toHaveBeenCalledWith('/push-sw.js', { scope: '/' })
  })
})
