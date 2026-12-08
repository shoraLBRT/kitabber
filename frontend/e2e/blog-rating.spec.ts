import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The top of blogs in the section «Рейтинг» (E14-04, FR-SEARCH, ADR-0206) in both profiles, against the fake API
// (e2e/fake-api.mjs): the places with their change, the period in the address, «Показать ещё», «Подписаться» in the rows
// and the states «загрузка», «пусто», «ошибка». The formula and the passes are the backend's: BlogRatingFormulaTests,
// BlogRatingApiTests and BlogRatingWorkersTests.

async function asOwnClient(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function open(page: Page, path = '/rating') {
  await page.goto(path)
  await waitForHydration(page)
  return page.getByTestId('blog-rating')
}

test.use({ actionTimeout: 10_000 })

test.describe('рейтинг блогов', () => {
  test.beforeEach(async ({ page }) => asOwnClient(page))

  test('показывает места и их динамику, «Показать ещё» дочитывает топ', async ({ page }) => {
    const rating = await open(page)
    await expect(page).toHaveTitle(/Рейтинг/)
    await expect(rating.getByRole('heading', { name: 'Топ блогов' })).toBeVisible()
    const rows = rating.getByTestId('rated-blog')
    await expect(rows).toHaveCount(20)
    await expect(rating.getByTestId('rated-blog-name').nth(0)).toHaveText('Борис')
    await expect(rating.getByTestId('rated-blog-name').nth(1)).toHaveText('Анна')
    const changes = rating.getByTestId('rated-blog-change')
    await expect(changes.nth(0)).toContainText('▲ 2')
    await expect(changes.nth(0)).toContainText('Выше на 2 места')
    await expect(changes.nth(1)).toContainText('▼ 1')
    await expect(changes.nth(2)).toContainText('Место не изменилось')
    await expect(changes.nth(3)).toContainText('новый')
    await expectNoHorizontalScroll(page)

    await press(rating.getByTestId('blog-rating-more'))
    await expect(rows).toHaveCount(23)
    await expect(rating.getByTestId('rated-blog-place').last()).toHaveText('23')
    await expect(rating.getByTestId('blog-rating-more')).toHaveCount(0)
  })

  test('период остаётся в адресе', async ({ page }) => {
    const rating = await open(page)
    await press(rating.getByRole('link', { name: 'За неделю' }))
    await page.waitForURL((url) => url.pathname === '/rating' && url.searchParams.get('period') === 'week')
    await expect(rating.getByTestId('rated-blog-name')).toHaveText(['Анна', 'Борис'])

    await open(page, '/rating?period=week')
    await expect(rating.getByRole('link', { name: 'За неделю' })).toHaveAttribute('aria-current', 'page')
    await expect(rating.getByTestId('rated-blog')).toHaveCount(2)
  })

  test('«Подписаться» в строке подписывает, гостя просит войти', async ({ page }) => {
    let rating = await open(page)
    await press(rating.getByTestId('rated-blog-subscribe').first())
    await expect(page.getByRole('dialog', { name: 'Вход' })).toBeVisible()

    await signIn(page)
    rating = await open(page, '/rating?period=week')
    // Анна is the reader: her own row has no button, so the only one is Борис's.
    const button = rating.getByTestId('rated-blog-subscribe')
    await expect(button).toHaveCount(1)
    await press(button)
    await expect(button).toHaveText('Вы подписаны')
    // The text changes before the server answers: leaving the page then would cancel the subscription.
    await expect(button).not.toHaveAttribute('aria-disabled', 'true')
    rating = await open(page, '/rating?period=week')
    await expect(rating.getByTestId('rated-blog-subscribe')).toHaveText('Вы подписаны')
  })

  test('поиск из раздела открывает результаты вместо рейтинга', async ({ page }) => {
    const rating = await open(page)
    const field = page.getByTestId('rating-search-field')
    await field.fill('книг')
    await field.press('Enter')
    await page.waitForURL((url) => url.searchParams.get('q') === 'книг')
    await expect(page.getByTestId('search-results')).toBeVisible()
    await expect(rating).toHaveCount(0)
  })

  test('загрузка, ошибка с «Повторить» и пустой период', async ({ page }) => {
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/blog-rating*', async (route) => {
      await held
      await route.fulfill({ json: { status: 'error' } })
    })
    const rating = await open(page)
    await expect(rating.getByTestId('blog-rating-loading')).toBeVisible()
    release()
    await expect(rating.getByText('Не удалось загрузить рейтинг.')).toBeVisible()

    await page.unroute('**/bff/blog-rating*')
    await page.route('**/bff/blog-rating*', (route) =>
      route.fulfill({ json: { status: 'found', page: { items: [], nextCursor: null } } }),
    )
    await press(rating.getByTestId('blog-rating-retry'))
    await expect(rating.getByTestId('blog-rating-empty')).toBeVisible()
    await expectNoHorizontalScroll(page)
  })
})
