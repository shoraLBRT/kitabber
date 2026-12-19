import type { Page } from '@playwright/test'
import {
  box,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  makeScrollable,
  press,
  test,
  waitForHydration,
} from './fixtures'

// The tabs of the feeds under the phone's header (E08-04b #413, docs/ui/feed.md, ADR-0224) in both profiles: on the
// phone (390 px) the strip is the way between the feeds, on the desktop (1440 px) the left menu is, and there is no strip.
const tabs = (page: Page) => page.getByRole('navigation', { name: 'Ленты', exact: true })
const current = (page: Page) => tabs(page).locator('[aria-current="page"]')

test('полоса вкладок под шапкой ведёт в каждую ленту и отмечает текущую', async ({ page }) => {
  await page.goto('/')
  await waitForHydration(page)
  const header = page.getByTestId('shell-header')
  if (!isTouch()) {
    // The desktop does not change: the feeds are in the left menu, the header is 64 px tall.
    await expect(page.getByTestId('feed-tabs')).toBeHidden()
    expect((await box(header)).height).toBe(64)
    const menu = page.getByRole('navigation', { name: 'Основное меню' })
    for (const name of ['Популярное', 'Свежее', 'Моя лента'])
      await expect(menu.getByRole('link', { name })).toBeVisible()
    return
  }

  await expect(tabs(page).getByRole('link')).toHaveText(['Популярное', 'Свежее', 'Моя лента'])
  await expect(current(page)).toHaveText('Популярное')
  const strip = await box(tabs(page))
  expect(strip.y).toBeGreaterThanOrEqual((await box(header.getByRole('button', { name: 'Поиск' }))).y + 40)
  expect(strip.width).toBe(page.viewportSize()!.width)
  expect((await box(header)).height).toBe(64 + 44)
  expect((await box(page.locator('main'))).y).toBeGreaterThanOrEqual(64 + 44)
  for (const link of await tabs(page).getByRole('link').all()) {
    expect((await box(link)).height).toBeGreaterThanOrEqual(44)
    await expect(link).toBeInViewport({ ratio: 1 })
  }

  for (const { name, path } of [
    { name: 'Свежее', path: '/new' },
    { name: 'Моя лента', path: '/my' },
    { name: 'Популярное', path: '/popular' },
  ]) {
    await press(tabs(page).getByRole('link', { name }))
    await page.waitForURL((url) => url.pathname === path)
    await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
    await expect(current(page)).toHaveText(name)
    await expectNoHorizontalScroll(page)
  }
})

test('топ за период — часть «Популярного»; вне лент полосы нет', async ({ page }) => {
  await page.goto('/top/week')
  await waitForHydration(page)
  if (isTouch()) {
    // The bottom bar marks «Лента» (#617), the strip «Популярное».
    await expect(page.getByTestId('tab-bar').locator('[aria-current="page"]')).toHaveText('Лента')
    await expect(current(page)).toHaveText('Популярное')
    await press(current(page))
    await page.waitForURL((url) => url.pathname === '/popular')
  } else {
    await expect(page.getByTestId('feed-tabs')).toBeHidden()
    // The left menu marks «Популярное» (#617), and it leads to /popular.
    const menu = page.getByRole('navigation', { name: 'Основное меню' })
    await expect(menu.locator('[aria-current="page"]')).toHaveText('Популярное')
    await press(menu.getByRole('link', { name: 'Популярное' }))
    await page.waitForURL((url) => url.pathname === '/popular')
    await expect(menu.getByRole('link', { name: 'Популярное' })).toHaveAttribute('aria-current', 'page')
  }

  await page.goto('/rating')
  await expect(page.getByTestId('feed-tabs')).toHaveCount(0)
  expect((await box(page.getByTestId('shell-header'))).height).toBe(64)
})

test('полоса прокручивается вбок, страница — нет; текущая вкладка видна сразу', async ({ page }) => {
  const { height, width } = page.viewportSize()!
  if (!isTouch()) {
    await page.goto('/my')
    await expect(page.getByTestId('feed-tabs')).toBeHidden()
    expect(width).toBe(1440)
    await expectNoHorizontalScroll(page)
    return
  }
  await page.setViewportSize({ width: 320, height })
  await page.goto('/new')
  await waitForHydration(page)
  await expectNoHorizontalScroll(page)

  // Narrower than the three labels, as with a large font.
  await page.setViewportSize({ width: 240, height })
  await page.goto('/my')
  await waitForHydration(page)
  const strip = tabs(page).getByRole('list')
  const first = tabs(page).getByRole('link', { name: 'Популярное' })
  await expect(current(page)).toHaveText('Моя лента')
  await expect(current(page)).toBeInViewport({ ratio: 0.99 })
  await expect(first).not.toBeInViewport({ ratio: 0.99 })
  expect(await page.evaluate(() => window.scrollY)).toBe(0)

  // A finger moves the strip back to its beginning.
  const area = await box(strip)
  const y = area.y + area.height / 2
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x: 40, y }] })
  for (let x = 55; x <= 220; x += 15)
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x, y }] })
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
  await expect.poll(() => strip.evaluate((el) => el.scrollLeft)).toBe(0)
  await expect(first).toBeInViewport({ ratio: 0.99 })
  expect(await page.evaluate(() => window.scrollX)).toBe(0)
})

test('полоса прячется и возвращается вместе с шапкой; нажатие на открытую ленту — наверх', async ({
  page,
}) => {
  await page.goto('/new')
  await makeScrollable(page)
  await page.evaluate(() => window.scrollTo(0, 800))
  if (!isTouch()) {
    await expect(page.getByTestId('feed-tabs')).toBeHidden()
    await expect.poll(async () => (await box(page.getByTestId('shell-header'))).y).toBe(0)
    return
  }
  await expect(tabs(page)).not.toBeInViewport()
  await page.evaluate(() => window.scrollTo(0, 600))
  await expect.poll(async () => (await box(tabs(page))).y).toBe(63)
  await press(current(page))
  await expect.poll(() => page.evaluate(() => window.scrollY)).toBe(0)
  await expect(page).toHaveURL(/\/new$/)
})

test('800 px: левого меню нет, полоса вкладок есть', async ({ page }) => {
  await page.setViewportSize({ width: 800, height: 900 })
  await page.goto('/new')
  await expect(page.locator('[data-column="menu"]')).toBeHidden()
  await expect(current(page)).toHaveText('Свежее')
  await expectNoHorizontalScroll(page)
})
