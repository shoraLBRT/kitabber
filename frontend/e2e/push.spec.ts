import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Browser push (E12-06, FR-NOTIFY, ADR-0200) in both profiles against the fake API (e2e/fake-api.mjs). The browser's
// push service is not reachable from a test, so the page gets a stand-in for the service worker's registration and
// the permission (installed before the page loads); everything else is the site's own: the button «Включить» on
// /notifications, the calls of /bff/push, the served service worker /push-sw.js and what it shows for a push. Sending
// a push and deleting a dropped subscription are the workers' and are tested by the backend (WebPushWorkersTests).

const endpoint = 'https://push.example.test/send/e2e'

async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

// A browser whose push service answers at once: the calls the page makes are counted in window.__push.
async function fakeBrowserPush(page: Page): Promise<void> {
  await page.addInitScript((endpoint) => {
    const calls = { permission: 0, register: 0, subscribe: 0, unsubscribe: 0 }
    let permission: NotificationPermission = 'default'
    let subscription: PushSubscription | null = null
    const made = {
      endpoint,
      expirationTime: null,
      toJSON: () => ({
        endpoint,
        expirationTime: null,
        keys: { p256dh: 'BPp256dh-key', auth: 'auth-secret' },
      }),
      unsubscribe: async () => {
        calls.unsubscribe++
        subscription = null
        return true
      },
    } as unknown as PushSubscription
    const pushManager = {
      getSubscription: async () => subscription,
      subscribe: async () => {
        calls.subscribe++
        subscription = made
        return made
      },
    }
    const registration = { pushManager } as unknown as ServiceWorkerRegistration
    let registered = false
    Object.defineProperty(navigator, 'serviceWorker', {
      configurable: true,
      value: {
        register: async () => {
          calls.register++
          registered = true
          return registration
        },
        getRegistration: async () => (registered ? registration : undefined),
        ready: Promise.resolve(registration),
      },
    })
    if (!('PushManager' in window))
      Object.defineProperty(window, 'PushManager', { value: function PushManager() {} })
    Object.defineProperty(Notification, 'permission', { configurable: true, get: () => permission })
    Notification.requestPermission = async () => {
      calls.permission++
      permission = 'granted'
      return permission
    }
    ;(window as unknown as { __push: typeof calls }).__push = calls
  }, endpoint)
}

const calls = (page: Page) =>
  page.evaluate(() => (window as unknown as { __push: Record<string, number> }).__push)

test.use({ actionTimeout: 10_000 })

test.describe('push-уведомления', () => {
  test('подписка — только по нажатию «Включить», «Выключить» снимает её', async ({ page }) => {
    await fakeBrowserPush(page)
    await signIn(page)
    await page.goto('/notifications')
    await waitForHydration(page)

    const toggle = page.getByTestId('push-toggle')
    await expect(toggle).toHaveAttribute('data-state', 'off')
    await expect(toggle).toContainText('Получайте уведомления в этом браузере, даже когда сайт закрыт.')
    // Opening the page registered the worker of the offline page (E17-03) and asked the person for nothing.
    expect(await calls(page)).toEqual({ permission: 0, register: 1, subscribe: 0, unsubscribe: 0 })
    await expectNoHorizontalScroll(page)

    const saved = page.waitForResponse((r) => r.url().endsWith('/bff/push/subscribe'))
    await press(toggle.getByRole('button', { name: 'Включить' }))
    const response = await saved
    expect(response.status()).toBe(204)
    expect(response.request().postDataJSON()).toMatchObject({
      endpoint,
      keys: { p256dh: 'BPp256dh-key', auth: 'auth-secret' },
    })
    await expect(toggle).toHaveAttribute('data-state', 'on')
    await expect(toggle).toContainText('Push-уведомления включены в этом браузере.')
    expect(await calls(page)).toEqual({ permission: 1, register: 2, subscribe: 1, unsubscribe: 0 })

    const removed = page.waitForResponse((r) => r.url().endsWith('/bff/push/unsubscribe'))
    await press(toggle.getByRole('button', { name: 'Выключить' }))
    expect((await removed).status()).toBe(204)
    await expect(toggle).toHaveAttribute('data-state', 'off')
    expect((await calls(page)).unsubscribe).toBe(1)
  })

  test('push открывает страницу своего уведомления', async ({ page }) => {
    await signIn(page)
    const id = '0195f3a0-0000-7000-8000-00000000e001'

    // What the service worker asks the site about a push: who acted, what they did and where it leads.
    const view = await page.request.get(`/bff/push/notifications/${id}`)
    expect(view.status()).toBe(200)
    expect(await view.json()).toEqual({
      title: 'Борис',
      body: 'ответил на ваш комментарий',
      url: '/u/-/0195f3a0-0000-7000-8000-00000000a001',
    })
    expect(
      (await page.request.get('/bff/push/notifications/0195f3a0-0000-7000-8000-0000000000ff')).status(),
    ).toBe(404)

    // The served worker shows that and opens that address on a click.
    const worker = await page.request.get('/push-sw.js')
    expect(worker.status()).toBe(200)
    expect(worker.headers()['content-type']).toContain('javascript')
    // Run here with a stand-in for the worker's scope; its requests go to the site with the person's session.
    const origin = new URL(page.url()).origin
    const listeners: Record<string, (event: unknown) => void> = {}
    const shown: unknown[] = []
    const opened: string[] = []
    const scope = {
      location: { origin },
      registration: {
        showNotification: async (title: string, options: unknown) => void shown.push({ title, options }),
      },
      clients: { matchAll: async () => [], openWindow: async (url: string) => void opened.push(url) },
      addEventListener: (type: string, listener: (event: unknown) => void) => (listeners[type] = listener),
      fetch: async (input: string) => {
        const answer = await page.request.get(input)
        return { ok: answer.ok(), json: () => answer.json() }
      },
    }
    new Function('self', await worker.text())(scope)
    let done: Promise<unknown> = Promise.resolve()
    const waitUntil = (p: Promise<unknown>) => (done = p)
    listeners.push!({ data: { json: () => ({ id }) }, waitUntil })
    await done
    const data = (shown[0] as { options: { data: { url: string } } }).options.data
    listeners.notificationclick!({ notification: { data, close: () => {} }, waitUntil })
    await done
    const result = { shown, opened }
    expect(result.shown).toEqual([
      {
        title: 'Борис',
        options: {
          body: 'ответил на ваш комментарий',
          tag: id,
          data: { url: '/u/-/0195f3a0-0000-7000-8000-00000000a001' },
        },
      },
    ])
    expect(result.opened).toEqual([new URL('/u/-/0195f3a0-0000-7000-8000-00000000a001', page.url()).href])
  })
})
