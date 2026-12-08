import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The topics of the section «Рейтинг» (E14-05, FR-SEARCH, ADR-0220) in both profiles, against the fake API
// (e2e/fake-api.mjs): by subscribers and by activity with the order in the address, «Подписаться» in the rows, «Показать
// ещё», the way to and from the top of blogs and the states «загрузка», «пусто», «ошибка». What counts as activity is the
// backend's: TopicActivityApiTests. Every test is a client and an account of its own.

async function open(page: Page, path = '/rating/topics') {
  await page.goto(path)
  await waitForHydration(page)
  return page.getByTestId('topic-rating')
}

const card = (n: number) => ({
  id: `topic-${n}`,
  name: `Тема ${n}`,
  nickname: `topic${n}`,
  description: null,
  subscriberCount: 30 - n,
  recentPostCount: n,
  subscribed: false,
})

test.use({ actionTimeout: 10_000 })

test.describe('темы в разделе «Рейтинг»', () => {
  test.beforeEach(async ({ page }) => {
    const octet = () => Math.floor(Math.random() * 254) + 1
    await page.setExtraHTTPHeaders({
      'x-fake-account': randomUUID(),
      'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    })
  })

  test('из рейтинга блогов ведёт ссылка «Темы», порядок — по подписчикам или по активности', async ({
    page,
  }) => {
    await page.goto('/rating')
    await waitForHydration(page)
    const sections = page.getByTestId('rating-sections')
    await expect(sections.getByRole('link', { name: 'Блоги' })).toHaveAttribute('aria-current', 'page')
    await press(sections.getByRole('link', { name: 'Темы' }))
    await page.waitForURL((url) => url.pathname === '/rating/topics')
    await expect(page).toHaveTitle(/Рейтинг тем/)
    const rating = page.getByTestId('topic-rating')
    const names = rating.getByTestId('rated-topic-name')
    await expect(names.first()).toHaveText('Книги')
    await expect(rating.getByTestId('rated-topic-subscribers').first()).toHaveText('41 подписчик')
    await expectNoHorizontalScroll(page)

    await press(rating.getByRole('link', { name: 'По активности' }))
    await page.waitForURL((url) => url.searchParams.get('order') === 'activity')
    await expect(names.nth(0)).toHaveText('Наука')
    await expect(names.nth(1)).toHaveText('Книги')
    await expect(rating.getByTestId('rated-topic-posts').first()).toHaveText('12 постов за 30 дней')

    await open(page, '/rating/topics?order=activity')
    await expect(rating.getByRole('link', { name: 'По активности' })).toHaveAttribute('aria-current', 'page')
    await expect(names.first()).toHaveText('Наука')
    await press(names.first())
    await page.waitForURL((url) => url.pathname === '/science')
  })

  test('«Подписаться» в строке подписывает, гостя просит войти', async ({ page }) => {
    let rating = await open(page)
    await press(rating.getByTestId('rated-topic-subscribe').first())
    await expect(page.getByRole('dialog', { name: 'Вход' })).toBeVisible()

    await page.goto('/auth/sign-in')
    await page.waitForURL((url) => url.pathname === '/')
    rating = await open(page, '/rating/topics?order=activity')
    const science = rating.getByTestId('rated-topic').filter({ hasText: 'Наука' })
    const button = science.getByTestId('rated-topic-subscribe')
    await expect(button).toHaveText('Подписаться')
    await press(button)
    await expect(button).toHaveText('Вы подписаны')
    await expect(science.getByTestId('rated-topic-subscribers')).toHaveText('1 подписчик')
    // The text changes before the server answers: leaving the page then would cancel the subscription.
    await expect(button).not.toHaveAttribute('aria-disabled', 'true')
    // The left menu lists the subscribed topics.
    if (!isTouch())
      await expect(
        page
          .getByTestId('shell-nav')
          .getByRole('region', { name: 'Темы' })
          .getByRole('listitem')
          .getByRole('link'),
      ).toHaveText(['Наука'])

    await open(page, '/rating/topics?order=activity')
    await expect(button).toHaveText('Вы подписаны')
    await press(button)
    await expect(button).toHaveText('Подписаться')
    await expect(science.getByTestId('rated-topic-subscribers')).toHaveText('0 подписчиков')
  })

  test('поиск из раздела открывает результаты', async ({ page }) => {
    await open(page)
    const field = page.getByTestId('rating-search-field')
    await field.fill('книг')
    await field.press('Enter')
    await page.waitForURL((url) => url.pathname === '/rating' && url.searchParams.get('q') === 'книг')
    await expect(page.getByTestId('search-results')).toBeVisible()
    await expect(page.getByTestId('rating-sections')).toHaveCount(0)
  })

  test('«Показать ещё» дочитывает темы и не повторяет показанные', async ({ page }) => {
    await page.route('**/bff/topic-rating*', (route) => {
      const next = new URL(route.request().url()).searchParams.get('cursor')
      // A topic whose number changed between the pages comes twice.
      const items = next ? [card(2), card(3)] : [card(1), card(2)]
      return route.fulfill({ json: { status: 'found', page: { items, nextCursor: next ? null : 'next' } } })
    })
    const rating = await open(page)
    await expect(rating.getByTestId('rated-topic')).toHaveCount(2)
    await press(rating.getByTestId('topic-rating-more'))
    await expect(rating.getByTestId('rated-topic-name')).toHaveText(['Тема 1', 'Тема 2', 'Тема 3'])
    await expect(rating.getByTestId('topic-rating-more')).toHaveCount(0)
  })

  test('загрузка, ошибка с «Повторить» и пустой список', async ({ page }) => {
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/topic-rating*', async (route) => {
      await held
      await route.fulfill({ json: { status: 'error' } })
    })
    const rating = await open(page)
    await expect(rating.getByTestId('topic-rating-loading')).toBeVisible()
    release()
    await expect(rating.getByText('Не удалось загрузить темы.')).toBeVisible()

    await page.unroute('**/bff/topic-rating*')
    await page.route('**/bff/topic-rating*', (route) =>
      route.fulfill({ json: { status: 'found', page: { items: [], nextCursor: null } } }),
    )
    await press(rating.getByTestId('topic-rating-retry'))
    await expect(rating.getByTestId('topic-rating-empty')).toBeVisible()
    await expectNoHorizontalScroll(page)
  })
})
