import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// The recommended posts of the section «Рейтинг» (E14-06, FR-SEARCH, ADR-0221) in both profiles, against the fake API
// (e2e/fake-api.mjs: the posts of «Читайте также» and one of «Книги», which comes first to its subscriber): the way from the
// rating, the words about what the list is made from, the published rules, an opened post leaving the list, «Подписаться» and
// the states. Which posts are chosen is the backend's: RecommendedPostRulesTests and RecommendedPostApiTests. Every test is a
// client and an account of its own.

async function open(page: Page) {
  await page.goto('/rating/posts')
  await waitForHydration(page)
  return page.getByTestId('recommended-posts')
}

async function signIn(page: Page) {
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

test.use({ actionTimeout: 10_000 })

test.describe('рекомендованные посты', () => {
  test.beforeEach(async ({ page }) => {
    const octet = () => Math.floor(Math.random() * 254) + 1
    await page.setExtraHTTPHeaders({
      'x-fake-account': randomUUID(),
      'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    })
  })

  test('из рейтинга ведёт ссылка «Посты»; гостю — популярное и ссылка на правила', async ({ page }) => {
    await page.goto('/rating')
    await waitForHydration(page)
    const link = page.getByTestId('rating-sections').getByRole('link', { name: 'Посты' })
    await press(link)
    await page.waitForURL((url) => url.pathname === '/rating/posts')
    await expect(link).toHaveAttribute('aria-current', 'page')
    await expect(page).toHaveTitle(/Рекомендованные посты/)
    const list = page.getByTestId('recommended-posts')
    await expect(list.getByTestId('recommended-post')).toHaveCount(8)
    await expect(list.getByTestId('recommended-posts-hint')).toContainText('популярные посты')
    await expectNoHorizontalScroll(page)
    await press(list.getByTestId('recommended-post-subscribe').first())
    await expect(page.getByRole('dialog', { name: 'Вход' })).toBeVisible()

    await open(page)
    await press(list.getByTestId('recommended-posts-rules'))
    await page.waitForURL((url) => url.pathname === '/recommendations')
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Правила рекомендаций')
    await expect(page.getByRole('heading', { level: 2, name: 'Рекомендованные посты' })).toBeVisible()
    await expect(page.getByTestId('static-page-placeholder')).toHaveCount(0)
  })

  test('подписка поднимает посты темы', async ({ page }) => {
    await signIn(page)
    const list = await open(page)
    const titles = list.getByTestId('embedded-post-title')
    await expect(titles.first()).toHaveText('Рекомендация 1')
    const book = list.getByTestId('recommended-post').filter({ hasText: 'Книга недели' })
    await expect(book.getByTestId('recommended-post-blog')).toHaveText('Книги')
    const button = book.getByTestId('recommended-post-subscribe')
    await press(button)
    await expect(button).toHaveText('Вы подписаны')
    // The text changes before the server answers: leaving the page then would cancel the subscription.
    await expect(button).not.toHaveAttribute('aria-disabled', 'true')

    await open(page)
    await expect(titles.first()).toHaveText('Книга недели')
    await expect(list.getByTestId('recommended-posts-hint')).toContainText('по вашим подпискам')
    await expect(button).toHaveText('Вы подписаны')
  })

  test('открытый пост уходит из подборки', async ({ page }) => {
    await signIn(page)
    const list = await open(page)
    const title = list.getByTestId('embedded-post-title').filter({ hasText: 'Рекомендация 2' })
    const opened = page.waitForResponse(
      (response) => response.url().endsWith('/bff/views') && response.request().method() === 'POST',
    )
    await press(title)
    await page.waitForURL((url) => url.pathname.endsWith('2c2'))
    await opened

    await open(page)
    await expect(list.getByTestId('recommended-post')).toHaveCount(7)
    await expect(title).toHaveCount(0)
  })

  test('загрузка, ошибка с «Повторить» и пустая подборка', async ({ page }) => {
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/recommended-posts', async (route) => {
      await held
      await route.fulfill({ json: { status: 'error' } })
    })
    const list = await open(page)
    await expect(list.getByTestId('recommended-posts-loading')).toBeVisible()
    release()
    await expect(list.getByText('Не удалось загрузить рекомендации.')).toBeVisible()

    await page.unroute('**/bff/recommended-posts')
    await page.route('**/bff/recommended-posts', (route) =>
      route.fulfill({ json: { status: 'found', list: { items: [], personal: false } } }),
    )
    await press(list.getByTestId('recommended-posts-retry'))
    await expect(list.getByTestId('recommended-posts-empty')).toBeVisible()
    await expectNoHorizontalScroll(page)
  })
})
