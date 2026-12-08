import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The feed «Популярное» (E08-05a, FR-FEED, ADR-0222) at /popular and on the home page in both profiles against the fake
// API (e2e/fake-api.mjs), which gives its three posts in an order of hotness that is not the order of «Свежее», two per
// page. The score itself and the cursor are the backend's (HotnessApiTests). The pinned post is in home-pin.spec.ts, the
// widget above the feed in editorial-widget.spec.ts, the pull on a phone in feed-gestures.spec.ts.

// The cursor of the second page of the fake API (the offset 2, base64url).
const secondPage = '/api/v1/feeds/popular?cursor=Mg'

type Item = { post: Record<string, unknown> }

/** The second page as the API would give it after the scores changed or the feed grew. */
async function changeSecondPage(page: Page, change: (items: Item[]) => Item[]): Promise<void> {
  await page.route(`**${secondPage}`, async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as { items: Item[] }
    await route.fulfill({ response, json: { ...body, items: change(body.items) } })
  })
}

for (const { place, path } of [
  { place: 'по своему адресу', path: '/popular' },
  { place: 'на главной', path: '/' },
])
  test.describe(`лента «Популярное» ${place}`, () => {
    test('первая страница приходит готовой с сервера', async ({ request }) => {
      const response = await request.get(path, { maxRedirects: 0 })
      expect(response.status()).toBe(200)
      const html = await response.text()
      expect(html).toContain('data-testid="feed-list"')
      expect(html).toContain('Книги осени')
      expect(html).toContain('Первый абзац поста.')
      expect(html).not.toContain('Короткий пост без заголовка.')
    })

    test('посты идут в порядке API, следующая страница подгружается сама', async ({ page }) => {
      await page.goto(path)
      await waitForHydration(page)
      await expect(page.getByRole('heading', { level: 1, name: 'Популярное' })).toBeVisible()
      const items = page.getByTestId('feed-item')
      await expect(items).toHaveCount(3)
      await expect(items.nth(0)).toContainText('Книги осени')
      await expect(items.nth(1)).toContainText('Привет, мир')
      await expect(items.nth(2)).toContainText('Короткий пост без заголовка.')
      await expect(page.getByTestId('feed-sentinel')).toHaveCount(0)
      await expectNoHorizontalScroll(page)
    })

    test('следующая страница ждёт прокрутки, «назад» из поста возвращает на место', async ({ page }) => {
      await changeSecondPage(page, (items) => [
        ...Array.from({ length: 12 }, (_, n) => ({
          ...items[0]!,
          post: {
            ...items[0]!.post,
            id: `0195f3a0-0000-7000-8000-00000000e${String(n).padStart(3, '0')}`,
            title: `Пост для прокрутки ${n + 1}`,
          },
        })),
        ...items,
      ])
      // A low screen: the end of the first page is further below it than the feed reads ahead.
      await page.setViewportSize({ width: page.viewportSize()!.width, height: 300 })
      const reads: string[] = []
      page.on('request', (request) => {
        if (request.url().includes('/api/v1/feeds/popular')) reads.push(request.url())
      })
      await page.addInitScript(() => {
        const sheet = new CSSStyleSheet()
        sheet.replaceSync('[data-testid="feed-item"] { min-height: 700px }')
        document.adoptedStyleSheets = [sheet]
      })
      await page.goto(path)
      await waitForHydration(page)
      const items = page.getByTestId('feed-item')
      await expect(items).toHaveCount(2)
      expect(reads).toEqual([])

      await items.nth(1).scrollIntoViewIfNeeded()
      await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight))
      await expect(items).toHaveCount(15)
      expect(reads).toHaveLength(1)

      const link = page.getByRole('link', { name: 'Привет, мир' })
      await link.scrollIntoViewIfNeeded()
      const scrolled = await page.evaluate(() => window.scrollY)
      expect(scrolled).toBeGreaterThan(300)
      await link.click()
      await expect(page.getByTestId('post-title')).toHaveText('Привет, мир')
      await page.goBack()
      await expect(items).toHaveCount(15)
      await expect.poll(() => page.evaluate(() => window.scrollY)).toBe(scrolled)
      expect(reads).toHaveLength(1)
    })

    test('пост, попавший на обе страницы, показан один раз', async ({ page, request }) => {
      const first = (await (await request.get('http://127.0.0.1:3102/api/v1/feeds/popular')).json()) as {
        items: Item[]
      }
      await changeSecondPage(page, (items) => [first.items[1]!, ...items])
      await page.goto(path)
      await waitForHydration(page)
      const items = page.getByTestId('feed-item')
      await expect(items.filter({ hasText: 'Короткий пост без заголовка.' })).toHaveCount(1)
      await expect(items).toHaveCount(3)
      await expect(items.filter({ hasText: 'Привет, мир' })).toHaveCount(1)
      await expect(items.nth(1)).toContainText('Привет, мир')
    })
  })

test('«Горячее» в переключателе и меню сайта ведут в ленту', async ({ page }) => {
  await page.goto('/top/week')
  await waitForHydration(page)
  const periods = page.getByRole('navigation', { name: 'Период' })
  await expect(periods.getByRole('link', { name: 'Горячее' })).not.toHaveAttribute('aria-current', 'page')
  await press(periods.getByRole('link', { name: 'Горячее' }))
  await page.waitForURL((url) => url.pathname === '/popular')
  await expect(periods.getByRole('link', { name: 'Горячее' })).toHaveAttribute('aria-current', 'page')
  await expect(page.getByTestId('feed-item')).toHaveCount(3)
  await expect(page).toHaveTitle(/Популярное/)

  await page.goto(isTouch() ? '/menu' : '/new')
  await waitForHydration(page)
  // The phone has no «Популярное» of its own until the tabs of the feeds (#413): «Лента» opens it on the home page.
  const link = isTouch()
    ? page.getByTestId('tab-bar').getByRole('link', { name: 'Лента' })
    : page.getByRole('navigation', { name: 'Основное меню' }).getByRole('link', { name: 'Популярное' })
  await press(link)
  await page.waitForURL((url) => url.pathname === (isTouch() ? '/' : '/popular'))
  await expect(page.getByTestId('feed-item').nth(1)).toContainText('Привет, мир')
})

test.describe('сбой', () => {
  // The refused read logs its 500 to the console; that one is expected.
  test.use({ missingResources: ['/api/v1/feeds/popular'] })

  test('пока лента читается, видна заглушка; сбой предлагает «Повторить», пустая лента ведёт в «Свежее»', async ({
    page,
  }) => {
    await page.goto('/top/week')
    await waitForHydration(page)
    let answer: 'fail' | 'empty' = 'fail'
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/api/v1/feeds/popular**', async (route) => {
      await held
      if (answer === 'fail') await route.fulfill({ status: 500, json: { status: 500, code: 'internal' } })
      else await route.fulfill({ json: { items: [], nextCursor: null } })
    })
    await press(page.getByRole('navigation', { name: 'Период' }).getByRole('link', { name: 'Горячее' }))
    await page.waitForURL((url) => url.pathname === '/popular')
    await expect(page.getByTestId('feed-loading')).toBeVisible()
    release()
    await expect(page.getByTestId('feed-error')).toBeVisible()

    answer = 'empty'
    await press(page.getByTestId('feed-error').getByRole('button', { name: 'Повторить' }))
    await expect(page.getByTestId('feed-empty')).toContainText('Популярных постов пока нет')
    await press(page.getByTestId('popular-fresh'))
    await page.waitForURL((url) => url.pathname === '/new')
  })
})
