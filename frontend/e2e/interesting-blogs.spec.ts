import type { Page } from '@playwright/test'
import { axeProblems, tabTo } from './accessibility'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The widget «Интересные блоги» of the right column (E14-07, ADR-0233) in both profiles against the fake API
// (e2e/fake-api.mjs), which offers «Дарья» and «Егор» without the client's subscriptions (kept per client address). On
// the desktop: the blogs, a subscription made in the widget, a guest's one finished after the sign-in, the keyboard and
// the states; a phone has no right column and never asks. Who is offered is the backend's: InterestingBlogsApiTests.

const path = '/api/v1/rating/blogs/interesting'
const widget = (page: Page) =>
  page.getByTestId('shell-aside').getByRole('region', { name: 'Интересные блоги' })
const names = (page: Page) => widget(page).getByTestId('interesting-blog-name')
const button = (page: Page, name = 'Дарья') =>
  widget(page).getByTestId('interesting-blog').filter({ hasText: name }).getByRole('button')

async function signIn(page: Page): Promise<void> {
  await page.goto('/')
  await press(page.getByTestId('shell-header').getByRole('link', { name: 'Войти' }))
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

test.use({ actionTimeout: 10_000 })

test.beforeEach(async ({ page }) => {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
})

test.describe('виджет «Интересные блоги»', () => {
  test.beforeEach(() => test.skip(isTouch(), 'На телефоне правой колонки нет'))

  test('подписка из виджета: строка остаётся, шапка блога согласна, после перезагрузки блога нет', async ({
    page,
  }) => {
    await signIn(page)
    await expect(names(page)).toHaveText(['Дарья', 'Егор'])
    await expect(button(page)).toHaveAccessibleName('Подписаться на «Дарья»')
    const answered = page.waitForResponse((r) => new URL(r.url()).pathname === '/bff/subscription')
    await press(button(page))
    await answered
    await expect(button(page)).toHaveText('Вы подписаны')
    await expect(names(page)).toHaveText(['Дарья', 'Егор'])

    // To the blog without a reload: its header agrees, and its change comes back to the widget.
    await press(names(page).first())
    await page.waitForURL((url) => url.pathname === '/u/darya')
    const header = page.getByTestId('subscribe-button')
    await expect(header).toHaveText('Вы подписаны')
    await press(header)
    await expect(button(page)).toHaveText('Подписаться')
    const again = page.waitForResponse((r) => new URL(r.url()).pathname === '/bff/subscription')
    await press(button(page))
    await again

    await page.reload()
    await expect(names(page)).toHaveText(['Егор'])
  })

  test('гость нажимает «Подписаться», входит и подписка оформляется сама', async ({ page }) => {
    // A page without posts: nothing but the widget finishes the subscription.
    await page.goto('/u/egor')
    await waitForHydration(page)
    await press(button(page))
    const dialog = page.getByRole('dialog', { name: 'Вход' })
    await dialog.getByLabel('Почта').fill('reader@example.com')
    await dialog.getByLabel('Пароль').fill('secret-1')
    const callback = page.waitForRequest((r) => new URL(r.url()).pathname === '/auth/callback')
    const subscribed = page.waitForResponse((r) => new URL(r.url()).pathname === '/bff/subscription')
    await press(dialog.getByRole('button', { name: 'Войти', exact: true }))
    await callback
    await subscribed
    await page.goto('/u/darya')
    await expect(page.getByTestId('subscribe-button')).toHaveText('Вы подписаны')
    await expect(names(page)).toHaveText(['Егор'])
  })

  test('с клавиатуры кнопка не теряет фокус, axe не находит ошибок', async ({ page }) => {
    await signIn(page)
    await page.goto('/u/egor')
    await waitForHydration(page)
    await expect(button(page)).toHaveText('Подписаться')
    await tabTo(page, button(page))
    await page.keyboard.press('Enter')
    await expect(button(page)).toHaveText('Вы подписаны')
    await expect(button(page)).toBeFocused()
    await expect(button(page)).not.toHaveAttribute('aria-disabled', 'true')
    expect(await axeProblems(page)).toEqual([])
  })
})

test.describe('виджет «Интересные блоги»: состояния', () => {
  test.use({ missingResources: [`${path}?limit=5`] })

  test('загрузка, ошибка с «Повторить» и пусто', async ({ page }) => {
    test.skip(isTouch(), 'На телефоне правой колонки нет')
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    const headers = { 'access-control-allow-origin': '*' }
    await page.route(`**${path}*`, async (route) => {
      await held
      await route.fulfill({ status: 503, headers, json: {} })
    })
    await page.goto('/')
    await expect(widget(page).getByTestId('widget-skeleton')).toBeVisible()
    release()
    await expect(widget(page).getByRole('alert')).toContainText('Не удалось загрузить')

    await page.unroute(`**${path}*`)
    await page.route(`**${path}*`, (route) => route.fulfill({ headers, json: { blogs: [] } }))
    await press(widget(page).getByRole('button', { name: 'Повторить' }))
    await expect(widget(page)).toContainText('Здесь появятся блоги, на которые стоит подписаться')
  })
})

test('телефон: правой колонки нет, и виджет не запрашивается', async ({ page }) => {
  test.skip(!isTouch(), 'Только телефон')
  const asked: string[] = []
  page.on('request', (request) => {
    if (request.url().includes(path)) asked.push(request.url())
  })
  await page.goto('/')
  await waitForHydration(page)
  await expect(page.locator('[data-column="aside"]')).toBeHidden()
  expect(asked).toEqual([])
})
