import type { APIRequestContext } from '@playwright/test'
import { expect, expectNoHorizontalScroll, test } from './fixtures'

// The post the editorial staff pinned on the main feeds (E07-14, FR-POST, ADR-0194) in both profiles against the fake
// API (e2e/fake-api.mjs): «Свежее» and «Популярное» show it first with «Закреплено» and «Материал редакции», even though
// it is the oldest post, and not again below; once unpinned it is back in its place. Who may pin and one pin at a time
// are the backend's (EditorialApiTests); the editorial panel is the admin's e2e.
const api = 'http://127.0.0.1:3102'
const oldest = '0195f3a0-0000-7000-8000-0000000000c1'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function pin(request: APIRequestContext, client: string, postId: string | null): Promise<void> {
  const response = await request.post(`${api}/__home-pin?client=${client}`, { data: { postId } })
  expect(response.status()).toBe(204)
}

for (const { feed, path } of [
  { feed: 'в «Свежем»', path: '/new' },
  { feed: 'в «Популярном» на главной', path: '/' },
])
  test(`закреплённый редакцией пост первый ${feed}, пока его не открепят`, async ({ page, request }) => {
    const client = newClient()
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
    await pin(request, client, oldest)

    await page.goto(path)
    const cards = page.getByTestId('feed-card')
    const first = cards.first()
    await expect(first.getByTestId('feed-card-pinned')).toHaveText('Закреплено')
    await expect(first.getByTestId('feed-card-editorial')).toHaveText('Материал редакции')
    await expect(first).toContainText('Привет, мир')
    await expect(page.getByTestId('feed-card-pinned')).toHaveCount(1)
    await expect(cards.filter({ hasText: 'Привет, мир' })).toHaveCount(1)
    await expectNoHorizontalScroll(page)

    await pin(request, client, null)
    await page.reload()
    await expect(cards.first()).toBeVisible()
    await expect(page.getByTestId('feed-card-pinned')).toHaveCount(0)
    await expect(cards.first()).not.toContainText('Привет, мир')
  })
