import type { APIRequestContext, Page } from '@playwright/test'
import { expect, isTouch, makeScrollable, press, test, waitForHydration } from './fixtures'

// The reader's exclusions on every read of the public feeds (ADR-0223) in both profiles against the fake API
// (e2e/fake-api.mjs), which applies the black list, the hidden and the opened posts by the token, as the API does: the
// pages after the first, «Показать новые» and a feed opened inside the site are read by the browser, so without the
// site's server in between they would come as to a guest. The comments are in black-list.spec.ts.
const api = 'http://127.0.0.1:3102'
const boris = '0195f3a0-0000-7000-8000-000000000002'
const hello = '0195f3a0-0000-7000-8000-0000000000c1'
const shortPost = '0195f3a0-0000-7000-8000-0000000000c2'
const autumnBooks = '0195f3a0-0000-7000-8000-0000000000c3'
const throughSite = '/bff/reader/api/v1/feeds/'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page): Promise<string> {
  const client = newClient()
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto(isTouch() ? '/menu' : '/new')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/' || url.pathname === '/new')
  await waitForHydration(page)
  return client
}

/** A write of the signed-in person from the page, so with its cookie and its address. */
async function put(page: Page, path: string, body?: object): Promise<void> {
  const status = await page.evaluate(
    async ([to, json]) =>
      (
        await fetch(to!, {
          method: 'PUT',
          ...(json ? { body: json, headers: { 'content-type': 'application/json' } } : {}),
        })
      ).status,
    [path, body ? JSON.stringify(body) : null],
  )
  expect(status).toBe(204)
}

async function publish(request: APIRequestContext, client: string, data: object): Promise<void> {
  const response = await request.post(`${api}/__fresh-arrival?client=${client}`, { data })
  expect(response.status()).toBe(201)
}

/** The addresses of the feeds the browser reads itself. */
function feedReads(page: Page): string[] {
  const reads: string[] = []
  page.on('request', (request) => {
    if (request.url().includes('/api/v1/feeds/') && !request.url().includes('/editorial'))
      reads.push(request.url())
  })
  return reads
}

/** The whole feed is read: nothing is left to load. */
async function expectEnd(page: Page): Promise<void> {
  await expect(page.getByTestId('feed-sentinel')).toHaveCount(0)
  await expect(page.getByTestId('feed-loading-more')).toHaveCount(0)
}

test.describe('исключения читателя в общих лентах', () => {
  test('«Свежее»: заблокированный, скрытый и просмотренный не приходят с подгрузкой', async ({
    page,
    request,
  }) => {
    const client = await signIn(page)
    await put(page, `/bff/hidden/posts/${shortPost}`)
    await page.goto('/settings/feeds')
    await waitForHydration(page)
    const saved = page.waitForResponse(
      (response) =>
        response.url().includes('/bff/preferences/feeds') && response.request().method() === 'PUT',
    )
    await page.getByRole('checkbox', { name: 'Скрывать просмотренные посты в лентах' }).check()
    expect((await saved).status()).toBe(204)
    const viewed = page.waitForResponse((response) => response.url().endsWith('/bff/views'))
    await page.goto(`/books/${autumnBooks}-knigi-oseni`)
    await viewed
    // Two new posts fill the first page, so all three excluded ones are on the later pages: the blocked author's and the
    // opened one on the second, left empty, the hidden one on the third.
    await publish(request, client, { title: 'Пост Бориса', author: 'boris' })
    await publish(request, client, { title: 'Новый первый' })
    await publish(request, client, { title: 'Новый второй' })

    await put(page, `/bff/blocks/${boris}`)

    const reads = feedReads(page)
    await page.goto('/new')
    await expect.poll(() => reads.length).toBe(2)
    await expectEnd(page)
    await expect(page.getByTestId('feed-card-title')).toHaveText([
      'Новый второй',
      'Новый первый',
      'Привет, мир',
    ])
    expect(reads.every((url) => url.includes(throughSite))).toBe(true)
  })

  for (const { feed, path } of [
    { feed: 'popular', path: '/popular' },
    { feed: 'top/week', path: '/top/week' },
  ])
    test(`${path}: скрытый пост не приходит со второй страницей`, async ({ page, request }) => {
      const second = (await (await request.get(`${api}/api/v1/feeds/${feed}?cursor=Mg`)).json()) as {
        items: { post: { id: string } }[]
      }
      await signIn(page)
      await put(page, `/bff/hidden/posts/${second.items[0]!.post.id}`)
      const answered = page.waitForResponse((response) => response.url().includes(`${throughSite}${feed}`))
      await page.goto(path)
      expect((await answered).headers()['cache-control']).toBe('private, no-store')
      await expectEnd(page)
      await expect(page.getByTestId('feed-item')).toHaveCount(2)
    })

  test('лента тега, открытая внутри сайта: поста заблокированного нет', async ({ page }) => {
    await signIn(page)
    await put(page, `/bff/blocks/${boris}`)
    await page.goto(`/books/${autumnBooks}-knigi-oseni`)
    await waitForHydration(page)
    const answered = page.waitForResponse((response) => response.url().includes(`${throughSite}tags/`))
    await press(page.getByTestId('post-blocks').getByRole('link', { name: '#Книги' }))
    expect((await answered).status()).toBe(200)
    await expect(page.getByTestId('feed-empty')).toBeVisible()
  })

  test('первая страница, целиком скрытая у читателя, не конец ленты', async ({ page }) => {
    await signIn(page)
    await put(page, `/bff/blocks/${boris}`)
    await put(page, `/bff/hidden/posts/${shortPost}`)
    await page.goto('/new')
    await expect(page.getByTestId('feed-card-title')).toHaveText(['Привет, мир'])
    await expectEnd(page)
  })

  test('«Показать новые» не считает и не ставит наверх пост заблокированного', async ({ page, request }) => {
    const client = await signIn(page)
    await put(page, `/bff/blocks/${boris}`)
    await page.clock.install()
    await page.goto('/new')
    await makeScrollable(page)
    const check = async () => {
      const checked = page.waitForResponse((response) => response.url().endsWith(`${throughSite}fresh`))
      await page.clock.fastForward('01:01')
      await checked
    }
    const banner = page.getByTestId('new-posts-show')

    await publish(request, client, { title: 'Новое от Бориса', author: 'boris' })
    await check()
    await expect(banner).toHaveCount(0)
    await publish(request, client, { title: 'Новое от Анны' })
    await check()
    // The fake's first page is two posts, both new, one left out: at least one is new, and the feed starts again from it.
    await expect(banner).toContainText('1 и больше')
    await press(banner)
    await expect(page.getByTestId('feed-card-title').first()).toHaveText('Новое от Анны')
    await expect(page.getByTestId('feed-list')).not.toContainText('Новое от Бориса')
  })

  test.describe('конец сессии', () => {
    // The bookmarks of the new page are the person's own: their read is refused once the session is over.
    test.use({ missingResources: [`/bff/bookmarks?ids=${hello}`] })

    test('сессия кончилась при открытой странице: лента идёт дальше как у гостя', async ({ page }) => {
      await signIn(page)
      await put(page, `/bff/hidden/posts/${hello}`)
      // The end of the first page is further below the screen than the feed reads ahead.
      await page.setViewportSize({ width: page.viewportSize()!.width, height: 300 })
      await page.addInitScript(() => {
        const sheet = new CSSStyleSheet()
        sheet.replaceSync('[data-testid="feed-item"] { min-height: 700px }')
        document.adoptedStyleSheets = [sheet]
      })
      const reads = feedReads(page)
      await page.goto('/new')
      await waitForHydration(page)
      await expect(page.getByTestId('feed-item')).toHaveCount(2)
      expect(reads).toEqual([])
      await page.context().clearCookies()
      await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight))
      await expect(page.getByTestId('feed-item')).toHaveCount(3)
      await expect(page.getByTestId('feed-item').last()).toContainText('Привет, мир')
      expect(reads).toHaveLength(1)
      expect(reads[0]).toContain(throughSite)
    })
  })

  test('гость читает API напрямую', async ({ page }) => {
    const reads = feedReads(page)
    await page.goto('/new')
    await expect(page.getByTestId('feed-item')).toHaveCount(3)
    expect(reads).toEqual([`${api}/api/v1/feeds/fresh?cursor=Mg`])
  })

  test('маршруты сайта открывают только свои чтения с проверенными параметрами', async ({ request }) => {
    const status = async (path: string) => (await request.get(`/bff/reader/api/v1/${path}`)).status()
    expect(await status('feeds/fresh?minRating=-10')).toBe(200)
    expect(await status('feeds/fresh?minRating=7')).toBe(400)
    expect(await status('feeds/fresh?cursor=eA')).toBe(400)
    expect(await status('feeds/top/century')).toBe(404)
    expect(await status('feeds/tags/2026')).toBe(404)
    expect(await status('feeds/blogs/..%2Fmy')).toBe(404)
    expect(await status(`posts/${hello}/comments?levels=0&sort=date`)).toBe(400)
    expect(await status(`posts/${hello}/comments?levels=3&sort=worst`)).toBe(400)
    expect(await status(`posts/${hello}`)).toBe(404)
    expect(await status('preferences/me')).toBe(404)
  })
})
