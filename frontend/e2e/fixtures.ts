import { expect, test as base, type Locator, type Page, type Request } from '@playwright/test'
import { appBannerKey } from '../utils/app-banner'
import { pendingHydrationsName } from '../utils/deferred-hydration'

// The page's requests to the site's own server still waiting for their answer (see endSession).
const siteRequestsInFlight = new WeakMap<Page, Set<Request>>()

// Shared fixtures of the e2e tests (docs/TESTING.md): a page that fails the test on any script error or console
// error (hydration mismatches included) or any breach of the Content-Security-Policy (#497), and small layout helpers.
export const test = base.extend<{
  page: Page
  missingResources: string[]
  allowedViolations: string[]
  cookieChoice: boolean
  appBanner: boolean
}>({
  // Paths a page is expected to fail to load, e.g. the broken avatar of the /ui showcase.
  missingResources: [[], { option: true }],
  // Directives of the Content-Security-Policy a test breaches on purpose: e2e/editor.spec.ts pastes a page with onclick
  // attributes, and Chrome reports script-src-attr even while parsing it into an inert document (nothing runs).
  allowedViolations: [[], { option: true }],
  // The visitor has already answered the cookie banner (E02-13, ADR-0066), so it covers nothing a test presses;
  // e2e/cookie-consent.spec.ts turns this off to see the banner.
  cookieChoice: [true, { option: true }],
  // The visitor has closed the banner «В приложение» before (#591, ADR-0229), for the same reason: the mobile profile is
  // an iPhone, where it shows. e2e/app-banner.spec.ts turns this on to see the banner.
  appBanner: [false, { option: true }],
  page: async ({ page, missingResources, allowedViolations, cookieChoice, appBanner, baseURL }, use) => {
    if (cookieChoice)
      await page.context().addCookies([{ name: 'cookie_consent', value: 'v1.analytics-0', url: baseURL! }])
    if (!appBanner)
      await page.context().addInitScript((key) => {
        try {
          localStorage.setItem(key, String(Date.now()))
        } catch {
          // about:blank has no storage, and no banner either.
        }
      }, appBannerKey)
    const inFlight = new Set<Request>()
    siteRequestsInFlight.set(page, inFlight)
    page.on('request', (request) => {
      if (request.url().startsWith(baseURL!)) inFlight.add(request)
    })
    page.on('requestfinished', (request) => inFlight.delete(request))
    page.on('requestfailed', (request) => inFlight.delete(request))

    const errors: string[] = []
    // Every resource or script the policy blocks (or would block, in report-only) fails the test, with what and why.
    await page.addInitScript(() => {
      document.addEventListener('securitypolicyviolation', (event) =>
        console.error(`CSP violation: ${event.effectiveDirective} blocked ${event.blockedURI || 'inline'}`),
      )
    })
    page.on('pageerror', (error) => errors.push(`pageerror: ${error.message}`))
    page.on('console', (message) => {
      const url = message.location().url
      if (missingResources.some((path) => url.endsWith(path))) return
      // Chrome's own line about a breach repeats the one of the listener above, which names the directive.
      if (/violates the following Content Security Policy/.test(message.text())) return
      const breach = /^CSP violation: (\S+)/.exec(message.text())
      if (breach && allowedViolations.includes(breach[1]!)) return
      if (message.type() === 'error' || /hydration/i.test(message.text()))
        errors.push(`console: ${message.text()}`)
    })
    await use(page)
    expect(errors, 'the page must not log errors').toEqual([])
  },
})

export { expect }

/** True in the mobile profile (touch screen): taps instead of clicks. */
export function isTouch(): boolean {
  return test.info().project.use.hasTouch === true
}

export async function press(locator: Locator): Promise<void> {
  if (isTouch()) await locator.tap()
  else await locator.click()
}

/**
 * Presses and waits until the site's server has answered at `path`. For a change shown before the answer: a page read
 * right after the press may otherwise be read before the change is stored, and shows the old state.
 */
export async function pressAndWait(page: Page, locator: Locator, path: string): Promise<void> {
  const answered = page.waitForResponse((response) => new URL(response.url()).pathname === path)
  await press(locator)
  await answered
}

export async function box(locator: Locator) {
  const rect = await locator.boundingBox()
  expect(rect, 'the element must be laid out').not.toBeNull()
  return rect!
}

/** The page does not scroll sideways: the document is exactly as wide as the window. */
export async function expectNoHorizontalScroll(page: Page): Promise<void> {
  const { scrollWidth, innerWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }))
  expect(scrollWidth).toBe(innerWidth)
}

/**
 * Waits until Nuxt has hydrated the server-rendered page. `page.goto` resolves on the load event, which can come
 * before hydration ends; a DOM change made in between is a hydration mismatch, and Vue then re-renders the changed
 * subtree, dropping the change (#300). Reads `isHydrating` of the Nuxt app that Vue keeps on the mount element, and
 * waits for the parts whose hydration is deferred to an idle moment (utils/deferred-hydration.ts, ADR-0264).
 */
export async function waitForHydration(page: Page): Promise<void> {
  await page.waitForFunction((key) => {
    type Mounted = { __vue_app__?: { $nuxt?: { isHydrating?: boolean } } }
    const app = (document.querySelector('#__nuxt') as Mounted | null)?.__vue_app__
    const pending = (globalThis as unknown as Record<symbol, number | undefined>)[Symbol.for(key)] ?? 0
    return app?.$nuxt?.isHydrating === false && pending === 0
  }, pendingHydrationsName)
}

/** Makes the page tall enough to scroll (the fake feeds are short); waits for hydration first. */
export async function makeScrollable(page: Page): Promise<void> {
  await waitForHydration(page)
  await page.evaluate(() => {
    const spacer = document.createElement('div')
    spacer.style.height = '3000px'
    spacer.dataset.testid = 'spacer'
    document.querySelector('main')!.append(spacer)
  })
}

/** A guest's «Войти»: in the header on the desktop, on the «Меню» screen (/menu) on the phone. */
export function signInLink(page: Page): Locator {
  return page
    .getByTestId(isTouch() ? 'menu-screen' : 'shell-header')
    .getByRole('link', { name: 'Войти', exact: true })
}

/**
 * Signs in for a test about something else: the site's sign-in without its window, from the fake provider back to the
 * home page (or where the account's settings send it). The window itself is signInFromShell.
 */
export async function signIn(page: Page): Promise<void> {
  const response = await page.goto('/auth/sign-in')
  expect(response?.ok(), 'the sign-in must end on a page of the site').toBe(true)
}

/** Fills the opened sign-in window and waits until the site has signed in and come back (#341). */
export async function passSignInWindow(page: Page): Promise<void> {
  const dialog = page.getByRole('dialog', { name: 'Вход' })
  await dialog.getByLabel('Почта').fill('reader@example.com')
  await dialog.getByLabel('Пароль').fill('secret-1')
  const callback = page.waitForResponse((response) => new URL(response.url()).pathname === '/auth/callback')
  await press(dialog.getByRole('button', { name: 'Войти', exact: true }))
  await callback
  // The address is the same before and after: the window is gone with the page it was opened on.
  await expect(dialog).toHaveCount(0)
  await waitForHydration(page)
}

/** Signs in as a person does, by «Войти» of the shell and its window; ends on the page it started on (#341). */
export async function signInFromShell(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  await waitForHydration(page)
  await press(signInLink(page))
  await passSignInWindow(page)
}

/** "Выйти" as the person presses it; done when the guest's page is open. */
export async function signOut(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  await waitForHydration(page)
  if (isTouch()) {
    await press(page.getByTestId('menu-screen').getByRole('button', { name: 'Выйти' }))
    await page.waitForURL((url) => url.pathname === '/')
  } else {
    await press(page.getByRole('button', { name: 'Меню профиля: Аккаунт' }))
    await press(page.getByRole('menuitem', { name: 'Выйти' }))
    // The address is the same before and after: the guest's header tells the new page.
    await expect(page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })).toBeVisible()
  }
}

/** Opens (height) or closes (null) the fake keyboard: the visual viewport is that tall, the window is not. */
export async function keyboard(page: Page, height: number | null) {
  await page.evaluate((visible) => {
    const viewport = window.visualViewport!
    if (visible === null) delete (viewport as unknown as Record<string, unknown>).height
    else Object.defineProperty(viewport, 'height', { configurable: true, get: () => visible })
    viewport.dispatchEvent(new Event('resize'))
  }, height)
}

/**
 * Ends the session while the page stays open, as its end on the server would: the cookies go, and no answer already on
 * its way brings the session back. The site renews its tokens of 3 seconds on almost every request (playwright.config.ts),
 * so the answer to a request sent before `clearCookies` would set a fresh session cookie after it (#247). Clears once
 * no request of the page to the site is waiting, and again until no session cookie is left.
 */
export async function endSession(page: Page): Promise<void> {
  const inFlight = siteRequestsInFlight.get(page) ?? new Set()
  await expect
    .poll(
      async () => {
        if (inFlight.size > 0) return false
        await page.context().clearCookies()
        const cookies = await page.context().cookies()
        return inFlight.size === 0 && !cookies.some((cookie) => cookie.name === 'auth.session')
      },
      { intervals: [50, 100, 250] },
    )
    .toBe(true)
}
