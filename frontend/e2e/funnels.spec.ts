import type { Page, Request } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Product analytics (E17-09, ADR-0268) in both profiles, against the fake API (e2e/fake-api.mjs), which keeps the
// funnel steps the site's server passed on: with the «Аналитические» consent the sign-up and publishing funnels report
// their steps under one random attempt id, to the site's own server only, and the API gets them without the session;
// without the consent the browser sends nothing and the site's server passes nothing on. Counting is the API's
// (FunnelApiTests); the admin panel's view of it: admin/e2e/metrics.spec.ts.
const api = 'http://127.0.0.1:3102'

type Step = { funnel: string; step: string; attempt: string }

function stepOf(request: Request): Step | null {
  if (!request.url().endsWith('/bff/funnel-step') || request.method() !== 'POST') return null
  return request.postDataJSON() as Step
}

/** Records the steps the page sends and where its scripts send data (fetch, XHR, beacons), to see it stays home. */
function watch(page: Page): { steps: Step[]; origins: Set<string> } {
  const seen = { steps: [] as Step[], origins: new Set<string>() }
  page.on('request', (request) => {
    const url = new URL(request.url())
    if (['fetch', 'xhr', 'ping', 'eventsource', 'websocket'].includes(request.resourceType()))
      seen.origins.add(url.origin)
    const step = stepOf(request)
    if (step) seen.steps.push(step)
  })
  return seen
}

async function consent(page: Page, baseURL: string, analytics: boolean): Promise<void> {
  await page
    .context()
    .addCookies([{ name: 'cookie_consent', value: `v1.analytics-${analytics ? 1 : 0}`, url: baseURL }])
}

async function codeFor(request: import('@playwright/test').APIRequestContext, email: string) {
  let letters: { code: string }[] = []
  await expect
    .poll(async () => {
      letters = await (await request.get(`${api}/__letters?to=${encodeURIComponent(email)}`)).json()
      return letters.length
    })
    .toBeGreaterThan(0)
  return letters.at(-1)!.code
}

async function register(page: Page, request: import('@playwright/test').APIRequestContext): Promise<void> {
  await page.goto('/register')
  await waitForHydration(page)
  const form = page.getByTestId('registration')
  const email = `funnel.${Date.now()}.${Math.random().toString(36).slice(2)}@example.com`
  await form.getByLabel('Почта').fill(email)
  await form.getByLabel('Пароль').fill('secret-1')
  await press(form.getByRole('button', { name: 'Зарегистрироваться' }))
  await expect(form.getByText(`Отправили код на ${email}`)).toBeVisible()
  await form.getByLabel('Код из письма').fill(await codeFor(request, email))
  await press(form.getByRole('button', { name: 'Подтвердить' }))
  await page.waitForURL((url) => url.pathname === '/')
}

async function receivedBy(request: import('@playwright/test').APIRequestContext, attempt: string) {
  return (await (await request.get(`${api}/__funnel-steps?attempt=${attempt}`)).json()) as (Step & {
    authorization: string | null
  })[]
}

test.describe('продуктовая аналитика', () => {
  test.use({ cookieChoice: false })

  test('с согласием шаги регистрации уходят одной попыткой на свой сервер и без сессии', async ({
    page,
    request,
    baseURL,
  }) => {
    await consent(page, baseURL!, true)
    const seen = watch(page)
    await register(page, request)

    await expect.poll(() => seen.steps.map((s) => s.step)).toEqual(['opened', 'code-sent', 'confirmed'])
    expect(new Set(seen.steps.map((s) => s.funnel))).toEqual(new Set(['signup']))
    const attempt = seen.steps[0]!.attempt
    expect(seen.steps.every((s) => s.attempt === attempt)).toBe(true)
    // The data stays at home: the scripts sent data only to the site and to our API (realtime, media), and the steps reached our API without the session.
    for (const origin of seen.origins) expect([new URL(baseURL!).origin, api]).toContain(origin)
    await expect.poll(async () => (await receivedBy(request, attempt)).length).toBe(3)
    expect((await receivedBy(request, attempt)).every((s) => s.authorization === null)).toBe(true)
  })

  test('с согласием редактор сообщает об открытии и публикации поста', async ({ page, request, baseURL }) => {
    await consent(page, baseURL!, true)
    await page.goto(isTouch() ? '/menu' : '/')
    const login = isTouch()
      ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
      : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
    await press(login)
    await page.waitForURL((url) => url.pathname === '/')
    const seen = watch(page)

    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await expect.poll(() => seen.steps.map((s) => s.step)).toContain('editor-opened')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Пост для воронки публикации.')
    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)

    await expect.poll(() => seen.steps.map((s) => s.step)).toContain('published')
    expect(new Set(seen.steps.map((s) => s.funnel))).toEqual(new Set(['publishing']))
    const attempt = seen.steps[0]!.attempt
    expect(seen.steps.every((s) => s.attempt === attempt)).toBe(true)
    for (const origin of seen.origins) expect([new URL(baseURL!).origin, api]).toContain(origin)
    await expect
      .poll(async () => (await receivedBy(request, attempt)).map((s) => s.step))
      .toContain('published')
  })

  test('без согласия браузер ничего не шлёт, а сервер сайта ничего не передаёт', async ({
    page,
    request,
    baseURL,
  }) => {
    await consent(page, baseURL!, false)
    const seen = watch(page)
    await register(page, request)
    expect(seen.steps).toEqual([])

    // A step sent by hand without the consent is answered as usual and goes no further.
    const attempt = crypto.randomUUID()
    const answer = await page.request.post('/bff/funnel-step', {
      data: { funnel: 'signup', step: 'opened', attempt },
      headers: { origin: new URL(baseURL!).origin },
    })
    expect(answer.status()).toBe(204)
    expect(await receivedBy(request, attempt)).toEqual([])
  })
})
