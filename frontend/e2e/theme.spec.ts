import { randomUUID } from 'node:crypto'
import type { Browser, Page } from '@playwright/test'
import brand from '../../brand/brand.json' with { type: 'json' }
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The theme before the first paint (E02-08, #199, ADR-0210) in both profiles. The site's scripts are held back, so what
// the page shows is what it was painted with first: the server's markup and the inline script of the head. The device
// always prefers the other theme than the one chosen. Every account here is its own (`x-fake-account` for the fake
// provider, `x-forwarded-for` for the fake API): the site's server remembers the theme per account.

type Theme = 'light' | 'dark'

const background = (theme: Theme) => {
  const hex = brand.palette[theme].background
  return `rgb(${[1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16)).join(', ')})`
}

/** Opens the page with the site's scripts held back and gives the release. */
async function openWithoutScripts(page: Page, path: string): Promise<() => Promise<void>> {
  let release = () => {}
  const released = new Promise<void>((resolve) => (release = resolve))
  const scripts = /\/_nuxt\/.*\.js$/
  await page.route(scripts, async (route) => {
    await released
    await route.continue()
  })
  await page.goto(path, { waitUntil: 'commit' })
  await page.waitForFunction(() => performance.getEntriesByName('first-contentful-paint').length > 0)
  return async () => {
    release()
    await waitForHydration(page)
    await page.unrouteAll({ behavior: 'wait' })
  }
}

/** Keeps every theme <html> has from the moment the page has a body, i.e. anything to paint. */
async function recordThemes(page: Page): Promise<() => Promise<string[]>> {
  await page.addInitScript(() => {
    const seen: string[] = []
    Object.assign(window, { seenThemes: seen })
    new MutationObserver(() => {
      if (!document.body) return
      const theme = document.documentElement.dataset.theme ?? 'system'
      if (seen.at(-1) !== theme) seen.push(theme)
    }).observe(document, {
      subtree: true,
      childList: true,
      attributes: true,
      attributeFilter: ['data-theme'],
    })
  })
  return () => page.evaluate(() => (window as unknown as { seenThemes: string[] }).seenThemes)
}

/** The switch where the person finds it: the left menu on the desktop, the «Меню» screen on the phone. */
const switchPath = () => (isTouch() ? '/menu' : '/about')
const themeSwitch = (page: Page) => page.getByTestId('theme-switch').filter({ visible: true })
const choice = (page: Page, name: string) => themeSwitch(page).getByRole('radio', { name })

async function choose(page: Page, name: string): Promise<void> {
  await press(themeSwitch(page).getByTitle(name))
  await expect(choice(page, name)).toBeChecked()
}

interface Person {
  'x-fake-account': string
  'x-forwarded-for': string
}

function newPerson(): Person {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { 'x-fake-account': randomUUID(), 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` }
}

async function signIn(page: Page, person: Person): Promise<void> {
  await page.setExtraHTTPHeaders({ ...person })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

async function newDevice(browser: Browser, baseURL: string): Promise<Page> {
  const { viewport, hasTouch, isMobile, userAgent, deviceScaleFactor } = test.info().project.use
  const context = await browser.newContext({
    baseURL,
    viewport,
    hasTouch,
    isMobile,
    userAgent,
    deviceScaleFactor,
    serviceWorkers: 'block',
  })
  await context.addCookies([{ name: 'cookie_consent', value: 'v1.analytics-0', url: baseURL }])
  return context.newPage()
}

for (const [theme, name, system] of [
  ['dark', 'Тёмная', 'light'],
  ['light', 'Светлая', 'dark'],
] as const) {
  test(`выбор гостя «${name}» действует с первой отрисовки`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: system })
    await page.goto(switchPath())
    await waitForHydration(page)
    await expect(page.locator('body')).toHaveCSS('background-color', background(system))
    await choose(page, name)

    const themes = await recordThemes(page)
    const release = await openWithoutScripts(page, switchPath())
    await expect(page.locator('html')).toHaveAttribute('data-theme', theme)
    await expect(page.locator('body')).toHaveCSS('background-color', background(theme))

    await release()
    await expect(choice(page, name)).toBeChecked()
    expect(await themes()).toEqual([theme])
  })
}

test('«Как в системе» следует настройке устройства, и сразу, и когда она меняется', async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'dark' })
  await page.goto(switchPath())
  await waitForHydration(page)
  await choose(page, 'Светлая')
  await expect(page.locator('body')).toHaveCSS('background-color', background('light'))
  await choose(page, 'Как в системе')

  const release = await openWithoutScripts(page, switchPath())
  await expect(page.locator('html')).not.toHaveAttribute('data-theme')
  await expect(page.locator('body')).toHaveCSS('background-color', background('dark'))
  await release()
  await expect(choice(page, 'Как в системе')).toBeChecked()
  await page.emulateMedia({ colorScheme: 'light' })
  await expect(page.locator('body')).toHaveCSS('background-color', background('light'))
})

test('выбор из профиля действует с первой отрисовки в новом браузере и после смены на другом устройстве', async ({
  page,
  browser,
  baseURL,
}) => {
  const person = newPerson()
  await page.emulateMedia({ colorScheme: 'light' })
  await signIn(page, person)
  await page.goto(switchPath())
  await waitForHydration(page)
  const save = () => page.waitForResponse((response) => response.url().endsWith('/bff/preferences/general'))
  let saved = save()
  await choose(page, 'Тёмная')
  expect((await saved).status()).toBe(204)

  const device = await newDevice(browser, baseURL!)
  try {
    await device.emulateMedia({ colorScheme: 'light' })
    await signIn(device, person)
    // As if this browser had never been used: only the account knows the choice.
    await device.evaluate(() => localStorage.clear())
    const themes = await recordThemes(device)
    let release = await openWithoutScripts(device, switchPath())
    await expect(device.locator('html')).toHaveAttribute('data-theme', 'dark')
    await expect(device.locator('body')).toHaveCSS('background-color', background('dark'))
    // The server drew the switch with the choice, not only the colours.
    await expect(choice(device, 'Тёмная')).toBeChecked()
    await release()
    await expect(choice(device, 'Тёмная')).toBeChecked()
    expect(await themes()).toEqual(['dark'])
    await expect.poll(() => device.evaluate(() => localStorage.getItem('theme'))).toBe('dark')

    // Changed on the first device: the second one opens with the new choice although its browser remembers the old.
    saved = save()
    await choose(page, 'Как в системе')
    expect((await saved).status()).toBe(204)
    release = await openWithoutScripts(device, switchPath())
    await expect(device.locator('html')).not.toHaveAttribute('data-theme')
    await expect(device.locator('body')).toHaveCSS('background-color', background('light'))
    await release()
    expect(await themes()).toEqual(['system'])
  } finally {
    await device.context().close()
  }
})

test('выбор в одной вкладке действует в другой открытой', async ({ page, context }) => {
  await page.emulateMedia({ colorScheme: 'light' })
  await page.goto(switchPath())
  await waitForHydration(page)
  const tab = await context.newPage()
  await tab.goto(switchPath())
  await waitForHydration(tab)
  await choose(tab, 'Тёмная')
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark')
  await expect(choice(page, 'Тёмная')).toBeChecked()
})
