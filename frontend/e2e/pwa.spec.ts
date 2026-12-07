import { createServer, request as send, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import type { BrowserContext, Page } from '@playwright/test'
import brand from '../../brand/brand.json' with { type: 'json' }
import { installPushWorker } from '../utils/push-worker'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The site as an installed app (E17-03, #198, ADR-0209) in both profiles with its real service worker: what Android and
// iOS need to install it, the offline page, what the worker keeps, and a new worker beside open tabs. Installing on a
// real phone is not something a test can do; Chromium's own check of installability is asked instead.

test.use({ serviceWorkers: 'allow', actionTimeout: 10_000 })

/** Waits until the worker the page registered is active. */
const workerReady = (page: Page) => page.evaluate(async () => void (await navigator.serviceWorker.ready))

/** Takes the network away once no page is loading anything: a cut prefetch would be an error in its console. */
async function goOffline(page: Page): Promise<void> {
  await page.goto('about:blank')
  await page.context().setOffline(true)
}

const offlineHeading = (page: Page) => page.getByRole('heading', { level: 1, name: 'Нет подключения' })

/** Everything the caches of the site hold: the names of the caches and the paths in them. */
const cached = (page: Page) =>
  page.evaluate(async () => {
    const paths: string[] = []
    const names = await caches.keys()
    for (const name of names)
      for (const request of await (await caches.open(name)).keys()) paths.push(new URL(request.url).pathname)
    return { names, paths }
  })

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

test.describe('установка', () => {
  test('браузер считает сайт устанавливаемым: манифест, значки, теги iOS', async ({ page }) => {
    await page.goto('/')
    await workerReady(page)

    const cdp = await page.context().newCDPSession(page)
    const { errors, data } = await cdp.send('Page.getAppManifest')
    expect(errors).toEqual([])
    const manifest = JSON.parse(data!)
    expect(manifest).toMatchObject({ id: '/', start_url: '/', scope: '/', display: 'standalone' })
    expect((await cdp.send('Page.getInstallabilityErrors')).installabilityErrors).toEqual([])

    // The size of every icon is the one it is named with.
    const touchIcon = page.locator('link[rel="apple-touch-icon"]')
    await expect(touchIcon).toHaveAttribute('sizes', '180x180')
    const icons = [...manifest.icons, { src: await touchIcon.getAttribute('href'), sizes: '180x180' }] as {
      src: string
      sizes: string
    }[]
    for (const { src, sizes } of icons) {
      const response = await page.request.get(src)
      expect(response.headers()['content-type']).toBe('image/png')
      const png = await response.body()
      expect(`${png.readUInt32BE(16)}x${png.readUInt32BE(20)}`).toBe(sizes)
    }
    expect((await page.request.get('/app-icons/64.png')).status()).toBe(404)

    await expect(page.locator('meta[name="apple-mobile-web-app-title"]')).toHaveAttribute(
      'content',
      manifest.name,
    )
    // Nothing was asked of the person.
    expect(await page.evaluate(() => Notification.permission)).not.toBe('granted')
  })
})

test('цвет строки состояния следует теме, выбранной на сайте', async ({ page }) => {
  const colours = () =>
    page
      .locator('meta[name="theme-color"]')
      .evaluateAll((tags) => tags.map((tag) => tag.getAttribute('content')))
  const { light, dark } = brand.palette
  await page.goto('/')
  await waitForHydration(page)
  expect(await colours()).toEqual([light.surface, dark.surface])
  await page.evaluate(() => localStorage.setItem('theme', 'dark'))
  await page.reload()
  await expect.poll(colours).toEqual([dark.surface, dark.surface])
})

test.describe('без сети', () => {
  test('страница открывается с понятным сообщением и загружается сама, когда сеть вернулась', async ({
    page,
    context,
  }) => {
    await page.goto('/')
    await workerReady(page)

    await goOffline(page)
    await page.goto('/about')
    await expect(offlineHeading(page)).toBeVisible()
    await expect(page.getByText('Проверьте интернет и попробуйте ещё раз')).toBeVisible()
    await expectNoHorizontalScroll(page)
    const retry = page.getByRole('link', { name: 'Повторить' })
    expect((await retry.boundingBox())!.height).toBeGreaterThanOrEqual(44)
    await press(retry)
    await expect(offlineHeading(page)).toBeVisible()
    expect(new URL(page.url()).pathname).toBe('/about')

    await context.setOffline(false)
    await expect(offlineHeading(page)).toBeHidden()
    await expect(page.getByTestId('shell-header').or(page.getByRole('main')).first()).toBeVisible()
    expect(new URL(page.url()).pathname).toBe('/about')
  })

  test('тема сообщения — та, что выбрана на сайте', async ({ page }) => {
    await page.goto('/')
    await workerReady(page)
    await page.evaluate(() => localStorage.setItem('theme', 'dark'))
    await goOffline(page)
    await page.goto('/')
    await expect(offlineHeading(page)).toBeVisible()
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  })

  test('в браузере не остаётся страниц и ответов вошедшего человека', async ({ page, context }) => {
    await page.goto('/')
    await workerReady(page)
    // Signing in and the person's own pages go through the worker.
    await signIn(page)
    for (const path of ['/notifications', '/messages', '/drafts']) {
      await page.goto(path)
      await waitForHydration(page)
    }
    expect(await page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true)
    const kept = await cached(page)
    expect(kept.paths).toEqual(['/offline.html'])
    expect(kept.names).toHaveLength(1)

    // The next person in this browser sees nothing of them without the network either.
    await context.clearCookies()
    await goOffline(page)
    for (const path of ['/notifications', '/messages']) {
      await page.goto(path)
      await expect(offlineHeading(page)).toBeVisible()
      await expect(page.locator('main')).toHaveText(
        /^\s*Нет подключения\s*Страница не открылась[^<]*Повторить\s*$/,
      )
    }
  })
})

test.describe('обновление сервис-воркера', () => {
  // The site behind a small proxy whose worker script the test changes, as a release of the site would.
  let proxy: Server
  let origin: string
  let script: (current: string) => string
  // The page that cannot be reached: the open tabs go on loading theirs.
  let unreachable: string | null

  test.beforeEach(async ({ baseURL }) => {
    script = (current) => current
    unreachable = null
    const site = new URL(baseURL!)
    proxy = createServer((incoming, answer) => {
      if (incoming.url === unreachable) return void incoming.socket.destroy()
      const forwarded = send(
        {
          host: site.hostname,
          port: site.port,
          path: incoming.url,
          method: incoming.method,
          headers: incoming.headers,
        },
        async (response) => {
          if (incoming.url !== '/push-sw.js') {
            answer.writeHead(response.statusCode!, response.headers)
            response.pipe(answer)
            return
          }
          const chunks: Buffer[] = []
          for await (const chunk of response) chunks.push(chunk as Buffer)
          answer.writeHead(200, {
            'content-type': 'text/javascript; charset=utf-8',
            'cache-control': 'no-cache',
          })
          answer.end(script(Buffer.concat(chunks).toString('utf8')))
        },
      )
      forwarded.on('error', () => answer.destroy())
      incoming.pipe(forwarded)
    })
    await new Promise<void>((resolve) => proxy.listen(0, '127.0.0.1', resolve))
    origin = `http://127.0.0.1:${(proxy.address() as AddressInfo).port}`
  })

  test.afterEach(async () => {
    proxy.closeAllConnections()
    await new Promise((resolve) => proxy.close(resolve))
  })

  /** Looks for a new worker and waits until it is installed and waiting. */
  const update = (page: Page) =>
    page.evaluate(async () => {
      const registration = (await navigator.serviceWorker.getRegistration())!
      await registration.update()
      while (!registration.waiting) await new Promise((resolve) => setTimeout(resolve, 20))
    })

  /** Closes the site's tabs and opens it again, until the waiting worker has taken over. */
  async function reopen(context: BrowserContext, tabs: Page[]): Promise<Page> {
    const page = await context.newPage()
    for (const tab of tabs) await tab.close()
    await expect(async () => {
      await page.goto('about:blank')
      await page.goto(origin)
      const waiting = await page.evaluate(
        async () => (await navigator.serviceWorker.getRegistration())!.waiting !== null,
      )
      expect(waiting).toBe(false)
    }).toPass()
    return page
  }

  test('новый воркер не трогает открытые вкладки и сменяет старый после них', async ({ page, context }) => {
    await page.goto(origin)
    await workerReady(page)
    await page.reload()
    await waitForHydration(page)
    const before = (await cached(page)).names
    await page.evaluate(() => {
      const state = window as unknown as { __open: boolean; __changes: number }
      state.__open = true
      state.__changes = 0
      navigator.serviceWorker.addEventListener('controllerchange', () => state.__changes++)
    })

    // A release with another offline page.
    script = (current) => current.replace(/("version":")[0-9a-f]+/, '$1next')
    await update(page)
    expect((await cached(page)).names.sort()).toEqual([...before, 'offline-next'].sort())

    // The tab was not reloaded, kept its worker and goes on working.
    const path = isTouch() ? '/menu' : '/new'
    await press(page.locator(`a[href="${path}"]:visible`).first())
    await page.waitForURL(origin + path)
    expect(
      await page.evaluate(() => {
        const state = window as unknown as { __open?: boolean; __changes?: number }
        return [state.__open, state.__changes]
      }),
    ).toEqual([true, 0])
    const second = await context.newPage()
    unreachable = '/about'
    await second.goto(`${origin}/about`)
    await expect(offlineHeading(second)).toBeVisible()
    unreachable = null
    await press(second.getByRole('link', { name: 'Повторить' }))
    await expect(offlineHeading(second)).toBeHidden()

    const reopened = await reopen(context, [page, second])
    await expect.poll(async () => (await cached(reopened)).names).toEqual(['offline-next'])
    unreachable = '/about'
    await reopened.goto(`${origin}/about`)
    await expect(offlineHeading(reopened)).toBeVisible()
  })

  test('браузер с прежним воркером push обновляется в той же регистрации, и push приходит', async ({
    page,
    context,
  }) => {
    await context.grantPermissions(['notifications'], { origin })
    // The worker as it was before the offline page: push alone, at the same address (ADR-0200).
    script = () =>
      `'use strict';\n(${installPushWorker.toString()})(self, {"fallback":"Новое уведомление"});\n`
    await page.goto(origin)
    await workerReady(page)
    // The tab belongs to the old worker, as the tabs of those who subscribed do.
    await page.reload()
    await workerReady(page)
    expect((await cached(page)).names).toEqual([])

    const cdp = await context.newCDPSession(page)
    const registrations = new Set<string>()
    cdp.on('ServiceWorker.workerRegistrationUpdated', (event) => {
      for (const { registrationId, scopeURL, isDeleted } of event.registrations)
        if (scopeURL === `${origin}/` && !isDeleted) registrations.add(registrationId)
    })
    await cdp.send('ServiceWorker.enable')
    await expect.poll(() => registrations.size).toBe(1)
    const [registrationId] = registrations

    script = (current) => current
    await update(page)
    const tab = await reopen(context, [page])
    await expect.poll(async () => (await cached(tab)).paths).toEqual(['/offline.html'])

    // The subscription belongs to the registration: it is the same one, and its push reaches the new worker.
    const next = await context.newCDPSession(tab)
    const after = new Set<string>()
    next.on('ServiceWorker.workerRegistrationUpdated', (event) => {
      for (const registration of event.registrations)
        if (registration.scopeURL === `${origin}/` && !registration.isDeleted)
          after.add(registration.registrationId)
    })
    await next.send('ServiceWorker.enable')
    await expect.poll(() => [...after]).toEqual([registrationId])
    // A headless browser shows no notifications: the worker's own call is recorded.
    const worker = context.serviceWorkers().find((one) => one.url() === `${origin}/push-sw.js`)!
    await worker.evaluate(() => {
      const scope = self as unknown as { registration: ServiceWorkerRegistration; __shown: string[] }
      scope.__shown = []
      scope.registration.showNotification = async (title) => void scope.__shown.push(title)
    })
    await next.send('ServiceWorker.deliverPushMessage', {
      origin,
      registrationId: registrationId!,
      data: JSON.stringify({ id: '0195f3a0-0000-7000-8000-00000000e001' }),
    })
    await expect
      .poll(() => worker.evaluate(() => (self as unknown as { __shown: string[] }).__shown))
      .toEqual(['Новое уведомление'])
  })
})
