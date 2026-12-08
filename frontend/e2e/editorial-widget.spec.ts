import type { APIRequestContext, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// The widget «Материалы редакции» above «Популярное» and «Свежее» (E08-11, FR-FEED, ADR-0196) in both profiles against
// the fake API (e2e/fake-api.mjs), where the materials of a client address are marked as the admin panel marks them on
// the real platform. Without materials there is no widget; with them it lists them, the latest marked first, and each
// leads to its post; an API that fails leaves the feed without the widget. The choice of the posts, the reader's
// exclusions and the cache are the backend's (EditorialApiTests); marking in the admin panel is the admin's e2e.
const api = 'http://127.0.0.1:3102'
const hello = '0195f3a0-0000-7000-8000-0000000000c1'
const books = '0195f3a0-0000-7000-8000-0000000000c3'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function mark(request: APIRequestContext, client: string, postIds: string[]): Promise<void> {
  const response = await request.post(`${api}/__editorial?client=${client}`, { data: { postIds } })
  expect(response.status()).toBe(204)
}

const widget = (page: Page) => page.getByRole('region', { name: 'Материалы редакции' })

test.describe('виджет «Материалы редакции»', () => {
  test('показывается над лентой, только когда материалы есть', async ({ page, request }) => {
    const client = newClient()
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })

    await page.goto('/new')
    await expect(page.getByTestId('feed-card').first()).toBeVisible()
    await waitForHydration(page)
    await expect(widget(page)).toHaveCount(0)

    await mark(request, client, [books, hello])
    await page.reload()
    const posts = widget(page).getByTestId('editorial-widget-post')
    await expect(posts).toHaveCount(2)
    await expect(posts.first()).toContainText('Книги осени')
    await expect(posts.nth(1)).toContainText('Привет, мир')
    await expect(posts.nth(1)).toHaveAttribute('href', new RegExp(`/${hello}-privet-mir$`))
    await expectNoHorizontalScroll(page)

    await page.goto('/popular')
    await expect(widget(page).getByTestId('editorial-widget-post')).toHaveCount(2)
    await page.goto('/')
    await expect(widget(page).getByTestId('editorial-widget-post')).toHaveCount(2)
    await waitForHydration(page)
    await press(widget(page).getByTestId('editorial-widget-post').nth(1))
    await page.waitForURL((url) => url.pathname.includes(hello))

    await mark(request, client, [])
    await page.goto('/new')
    await expect(page.getByTestId('feed-card').first()).toBeVisible()
    await waitForHydration(page)
    await expect(widget(page)).toHaveCount(0)
  })
})

test.describe('виджет «Материалы редакции»: ошибка', () => {
  test.use({ missingResources: ['/bff/editorial'] })

  test('недоступный API оставляет ленту без виджета', async ({ page, request }) => {
    const client = newClient()
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
    await mark(request, client, [hello])
    let asked = false
    await page.route('**/bff/editorial', async (route) => {
      asked = true
      await route.fulfill({ status: 502, body: '' })
    })
    await page.goto('/new')
    await expect(page.getByTestId('feed-card').first()).toBeVisible()
    await waitForHydration(page)
    await expect.poll(() => asked).toBe(true)
    await expect(widget(page)).toHaveCount(0)
  })
})
