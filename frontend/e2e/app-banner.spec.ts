import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { box, expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'
import { appBannerDays } from '../utils/app-banner'

// The banner «В приложение» (#591, docs/spec.md section 5, ADR-0229) in both profiles: the phone sees it in the browser
// and the desktop never does. Every other test starts with it closed (the `appBanner` fixture). The mobile profile is an
// iPhone by its user agent; Android is the same phone with Chrome's, and the browser's offer is made by the test, as a
// Chromium without a window makes none. Installing for real is checked by hand.
test.use({ appBanner: true })

const banner = (page: Page) => page.getByRole('region', { name: 'В приложение' })
const closeButton = (page: Page) =>
  banner(page).getByRole('button', { name: 'Закрыть предложение установить приложение' })

async function open(page: Page, path = '/') {
  await page.goto(path)
  await waitForHydration(page)
}

/** Chromium's offer to install; the dialog's answer is `outcome`. `window.prompts` counts the dialogs opened. */
const offer = (outcome: 'accepted' | 'dismissed') => `{
  window.prompts = 0
  const event = new Event('beforeinstallprompt', { cancelable: true })
  event.prompt = async () => { window.prompts++ }
  event.userChoice = Promise.resolve({ outcome: '${outcome}' })
  window.dispatchEvent(event)
}`
const prompts = (page: Page) => page.evaluate(() => (window as unknown as { prompts: number }).prompts)

test.describe('iPhone', () => {
  test('баннер объясняет, как добавить сайт, и ничего не перекрывает', async ({ page }) => {
    await page.addInitScript(() => {
      const shifts: number[] = []
      Object.assign(window, { shifts })
      new PerformanceObserver((list) => {
        for (const entry of list.getEntries()) shifts.push((entry as unknown as { value: number }).value)
      }).observe({ type: 'layout-shift', buffered: true })
    })
    await open(page, '/new')
    if (!isTouch()) {
      await expect(banner(page)).toHaveCount(0)
      return
    }
    await expect(banner(page)).toContainText('«Поделиться»')
    await expect(banner(page)).toContainText('«На экран „Домой“»')
    await expectNoHorizontalScroll(page)

    const place = await box(banner(page))
    expect(place.y + place.height).toBeLessThanOrEqual((await box(page.getByTestId('tab-bar'))).y)
    // The floating «Написать» rises over the banner, and both are there to be pressed.
    await expect
      .poll(async () => {
        const write = await box(page.getByTestId('write-button'))
        return write.y + write.height
      })
      .toBeLessThanOrEqual(place.y)
    // The tabs of the feeds at the other edge of the screen stay clear (ADR-0224).
    const header = await box(page.getByTestId('shell-header'))
    expect(header.y + header.height).toBeLessThan(place.y)
    // The page did not move when the banner came.
    const shifts = await page.evaluate(() => (window as unknown as { shifts: number[] }).shifts)
    expect(shifts.reduce((sum, value) => sum + value, 0)).toBeLessThan(0.1)
    // The end of the page can be scrolled out from under it.
    await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight))
    const end = await page.getByTestId('shell').locator('main').boundingBox()
    expect(end!.y + end!.height).toBeLessThanOrEqual(place.y)
  })

  test('закрытый баннер не возвращается, пока не пройдёт срок', async ({ page }) => {
    test.skip(!isTouch(), 'на десктопе баннера нет')
    await open(page)
    await press(closeButton(page))
    await expect(banner(page)).toHaveCount(0)
    // «Написать» is back in its place.
    await expect(page.getByTestId('write-button')).not.toHaveAttribute('style', /translateY/)
    await open(page, '/new')
    await expect(page.getByTestId('write-button')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)

    await page.clock.setFixedTime(Date.now() + (appBannerDays + 1) * 24 * 60 * 60 * 1000)
    await open(page)
    await expect(banner(page)).toBeVisible()
  })

  test('в установленном приложении баннера нет', async ({ page }) => {
    // What Safari says in an app opened from the Home Screen.
    await page.addInitScript(() => Object.defineProperty(navigator, 'standalone', { value: true }))
    await open(page)
    await expect(page.getByTestId('shell')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
  })

  test('на странице поста место внизу остаётся панели действий', async ({ page }) => {
    await open(page, '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir')
    await expect(page.getByTestId('post-actions')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
  })

  test('доступен: axe в обеих темах, закрывается с клавиатуры, фокус не теряется', async ({ page }) => {
    test.skip(!isTouch(), 'на десктопе баннера нет')
    await open(page)
    await expect(banner(page)).toBeVisible()
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme })
      expect(await axeProblems(page)).toEqual([])
    }
    const cross = await box(closeButton(page))
    expect(Math.min(cross.width, cross.height)).toBeGreaterThanOrEqual(44)
    await closeButton(page).focus()
    await page.keyboard.press('Enter')
    await expect(banner(page)).toHaveCount(0)
    await expect(page.locator('#content')).toBeFocused()
  })
})

test.describe('первый визит', () => {
  test.use({ cookieChoice: false })

  test('баннер ждёт ответа о cookie и не перекрывает его', async ({ page }) => {
    await open(page)
    const cookies = page.getByTestId('cookie-banner')
    await expect(cookies).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
    await press(cookies.getByRole('button', { name: 'Только необходимые' }))
    await expect(cookies).toHaveCount(0)
    if (isTouch()) await expect(banner(page)).toBeVisible()
    else await expect(banner(page)).toHaveCount(0)
  })
})

test.describe('Android', () => {
  test.use({
    userAgent:
      'Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36',
  })

  test('без предложения браузера баннера нет; с ним кнопка открывает установку', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('shell')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
    await page.evaluate(offer('accepted'))
    if (!isTouch()) {
      await expect(banner(page)).toHaveCount(0)
      return
    }
    await press(banner(page).getByRole('button', { name: 'Установить', exact: true }))
    await expect(banner(page)).toHaveCount(0)
    expect(await prompts(page)).toBe(1)
  })

  test('предложение, пришедшее до запуска приложения, не теряется; отказ запоминается', async ({ page }) => {
    test.skip(!isTouch(), 'на десктопе баннера нет')
    // The head has been read, the scripts of the app have not run yet.
    await page.addInitScript(
      `document.addEventListener('readystatechange', () => { if (document.readyState === 'interactive') ${offer('dismissed')} })`,
    )
    await open(page)
    await press(banner(page).getByRole('button', { name: 'Установить', exact: true }))
    await expect(banner(page)).toHaveCount(0)
    expect(await prompts(page)).toBe(1)
    await page.reload()
    await waitForHydration(page)
    await expect(page.getByTestId('write-button')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
  })

  test('в установленном приложении баннера нет и с предложением браузера', async ({ page }) => {
    // The window of an installed app: Playwright cannot open one, so its media query is answered here.
    await page.addInitScript(() => {
      const real = window.matchMedia.bind(window)
      window.matchMedia = (query) => real(query.includes('display-mode: standalone') ? 'all' : query)
    })
    await open(page)
    await page.evaluate(offer('accepted'))
    await expect(page.getByTestId('shell')).toBeVisible()
    await expect(banner(page)).toHaveCount(0)
  })
})
