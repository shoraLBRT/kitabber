import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The static pages (E15-15, #169, ADR-0178) in both profiles against the fake API (e2e/fake-api.mjs): the text is in
// the HTML of the first render, the menu (the left column on a desktop, the «Меню» screen on a phone) and the footer of
// the right column link every page, a page without a saved text shows its placeholder, and a page that failed to load
// offers «Повторить». The drawing rules are in tests/static/StaticPageView.spec.ts.

const pages = [
  { path: '/about', label: 'О проекте' },
  { path: '/rules', label: 'Правила' },
  { path: '/privacy', label: 'Конфиденциальность' },
  { path: '/recommendations', label: 'Правила рекомендаций' },
]

test.use({ actionTimeout: 10_000 })

test('страница рендерится на сервере: текст уже в HTML', async ({ request }) => {
  const response = await request.get('/rules')

  expect(response.status()).toBe(200)
  const html = await response.text()
  expect(html).toContain('Правила сайта')
  expect(html).toContain('Уважайте собеседников.')
  expect(html).toContain('Без спама')
})

test('страница с текстом показывает заголовки, абзацы и списки', async ({ page }) => {
  await page.goto('/rules')

  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Правила сайта')
  await expect(page.getByRole('heading', { level: 2, name: 'Общее' })).toBeVisible()
  await expect(page.getByTestId('static-page-body').getByRole('listitem')).toHaveText([
    'Без оскорблений',
    'Без спама',
  ])
  await expect(page.getByTestId('static-page-updated')).toContainText('2026')
  await expectNoHorizontalScroll(page)
})

test('ссылки на все страницы есть в меню и в подвале', async ({ page }) => {
  if (isTouch()) {
    await page.goto('/menu')
    const menu = page.getByTestId('menu-screen')
    for (const { path, label } of pages)
      await expect(menu.getByRole('link', { name: label, exact: true })).toHaveAttribute('href', path)
  } else {
    await page.goto('/rules')
    const nav = page.getByTestId('shell-nav')
    const footer = page.getByTestId('shell-footer')
    await expect(footer).toBeVisible()
    for (const { path, label } of pages) {
      await expect(nav.getByRole('link', { name: label, exact: true })).toHaveAttribute('href', path)
      await expect(footer.getByRole('link', { name: label, exact: true })).toHaveAttribute('href', path)
    }
  }
})

test('страница без текста показывает заглушку, переход по ссылке — без перезагрузки', async ({ page }) => {
  await page.goto(isTouch() ? '/menu' : '/rules')
  await waitForHydration(page)
  const links = isTouch() ? page.getByTestId('menu-screen') : page.getByTestId('shell-footer')

  await press(links.getByRole('link', { name: 'Конфиденциальность', exact: true }))

  await expect(page).toHaveURL(/\/privacy$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Политика конфиденциальности')
  await expect(page.getByTestId('static-page-placeholder')).toContainText('Текст этой страницы ещё готовится')
})

test.describe('сбой загрузки', () => {
  // The failed answer of the site's server is expected here; the browser reports it in the console.
  test.use({ missingResources: ['/bff/static-page?slug=about'] })

  test('показывает «Повторить», повтор открывает страницу', async ({ page }) => {
    await openFailedThenRetry(page)
  })
})

async function openFailedThenRetry(page: Page) {
  await page.goto(isTouch() ? '/menu' : '/rules')
  await waitForHydration(page)
  await page.route('**/bff/static-page**', (route) =>
    route.fulfill({ status: 500, json: { status: 500, code: 'internal' } }),
  )
  const links = isTouch() ? page.getByTestId('menu-screen') : page.getByTestId('shell-footer')

  await press(links.getByRole('link', { name: 'О проекте', exact: true }))

  await expect(page.getByTestId('static-page').getByRole('alert')).toBeVisible()
  await page.unroute('**/bff/static-page**')
  await press(page.getByTestId('static-page').getByRole('button', { name: 'Повторить' }))
  await expect(page.getByTestId('static-page-placeholder')).toBeVisible()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('О проекте')
}
