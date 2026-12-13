import type { APIRequestContext, Browser, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The key scenarios end to end (E17-07, docs/E2E_SCENARIOS.md) in both profiles against the fakes: one person's way
// through several features, each step reading what the step before it left in the fake API (e2e/fake-api.mjs), rather
// than a seeded state. Tagged @journey: `pnpm exec playwright test --grep @journey` runs them alone. Each feature's own
// states and failures stay with its own spec (registration, publish, subscriptions, comments, notifications).
//
// Anna and Boris are two browsers of one client address, as the fake keeps feeds, comments of new posts and
// notifications by it, so the parallel tests never meet. The fake provider signs the new registration in as Анна.
const api = 'http://127.0.0.1:3102'
const borisAccount = '0195f3a0-0000-7000-8000-000000000002'

function clientAddress(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function newBrowser(browser: Browser, baseURL: string, headers: Record<string, string>): Promise<Page> {
  const context = await browser.newContext({
    baseURL,
    viewport: test.info().project.use.viewport,
    hasTouch: isTouch(),
    isMobile: test.info().project.use.isMobile,
    locale: 'ru-RU',
    timezoneId: 'Europe/Moscow',
    serviceWorkers: 'block',
    extraHTTPHeaders: headers,
  })
  await context.addCookies([{ name: 'cookie_consent', value: 'v1.analytics-0', url: baseURL }])
  return context.newPage()
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function open(page: Page, path: string): Promise<void> {
  await page.goto(path)
  await waitForHydration(page)
}

async function codeFor(request: APIRequestContext, email: string): Promise<string> {
  let letters: { code: string }[] = []
  await expect
    .poll(async () => {
      letters = await (await request.get(`${api}/__letters?to=${encodeURIComponent(email)}`)).json()
      return letters.length
    })
    .toBeGreaterThan(0)
  return letters.at(-1)!.code
}

async function register(page: Page, request: APIRequestContext): Promise<void> {
  await open(page, '/register')
  const form = page.getByTestId('registration')
  const email = `journey.${Date.now()}.${Math.random().toString(36).slice(2)}@example.com`
  await form.getByLabel('Почта').fill(email)
  await form.getByLabel('Пароль').fill('secret-1')
  await press(form.getByRole('button', { name: 'Зарегистрироваться' }))
  await expect(form.getByText(`Отправили код на ${email}`)).toBeVisible()
  await form.getByLabel('Код из письма').fill(await codeFor(request, email))
  await press(form.getByRole('button', { name: 'Подтвердить' }))
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

/** Waits until the editor's history (`data-step`) stops moving: Editor.js reports changes in batches after them. */
async function historySettled(page: Page): Promise<void> {
  const editor = page.getByTestId('block-editor')
  let last = ''
  await expect
    .poll(
      async () => {
        const now = (await editor.getAttribute('data-step')) ?? ''
        const same = now === last
        last = now
        return same && now !== '0'
      },
      { intervals: [800] },
    )
    .toBe(true)
}

/** Writes a long read — a title and three paragraphs — in the topic «Книги», publishes it and returns its address. */
async function publishLongRead(page: Page, title: string, paragraphs: string[]): Promise<string> {
  await open(page, '/write')
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await page.getByTestId('editor-title').fill(title)
  await press(page.locator('.ce-paragraph').first())
  for (const [i, text] of paragraphs.entries()) {
    if (i > 0) {
      // Enter only once the history has taken the typing: a change Editor.js reports during the key loses the key
      // (as in e2e/editor.spec.ts).
      await historySettled(page)
      await page.keyboard.press('Enter')
      await expect(page.locator('.ce-paragraph').nth(i)).toBeFocused()
    }
    await page.keyboard.type(text)
  }
  await expect(page.locator('.ce-paragraph')).toHaveText(paragraphs)
  await press(page.getByTestId('editor-topic').getByRole('button'))
  await press(page.getByRole('menuitem', { name: 'Книги' }))
  await expect(page.getByTestId('editor-topic')).toContainText('Книги')
  const published = page.waitForResponse(
    (r) => /\/publish$/.test(new URL(r.url()).pathname) && r.request().method() === 'POST',
  )
  await press(page.getByTestId('editor-publish'))
  expect((await published).ok()).toBe(true)
  await page.waitForURL(/\/books\/[0-9a-f-]{36}$/)
  return new URL(page.url()).pathname
}

test.use({ actionTimeout: 10_000 })

test.describe('сквозные сценарии @journey', () => {
  test('регистрация → лонгрид → «Свежее» → подписчик читает в «Моей ленте» и комментирует → уведомление автору', async ({
    page,
    request,
    browser,
    baseURL,
  }) => {
    const address = { 'x-forwarded-for': clientAddress() }
    await page.setExtraHTTPHeaders(address)
    const title = `Книги зимы ${Math.random().toString(36).slice(2, 8)}`
    const paragraphs = [
      'Зимой я читаю медленно и много.',
      'Первая книга — о северных городах.',
      'Вторая — о том, как пишутся письма.',
    ]

    // Boris already follows Anna's blog.
    const boris = await newBrowser(browser, baseURL!, { ...address, 'x-fake-account': borisAccount })
    await signIn(boris)
    await open(boris, '/u/anna')
    const subscription = boris.getByTestId('subscription')
    const subscribed = boris.waitForResponse((r) => new URL(r.url()).pathname === '/bff/subscription')
    await press(subscription.getByRole('button', { name: 'Подписаться' }))
    expect((await subscribed).ok()).toBe(true)
    await expect(subscription.getByTestId('subscriber-count')).toHaveText('1 подписчик')

    // Anna registers, writes a long read in a topic and publishes it: it opens on its page.
    await register(page, request)
    const path = await publishLongRead(page, title, paragraphs)
    const post = page.getByTestId('post')
    await expect(post.getByRole('heading', { level: 1, name: title })).toBeVisible()
    for (const text of paragraphs) await expect(post).toContainText(text)
    await expect(post.getByTestId('post-author')).toHaveAttribute('href', '/u/anna')
    await expectNoHorizontalScroll(page)

    // It leads «Свежее», the newest post.
    await open(page, '/new')
    await expect(page.getByTestId('feed-card').first()).toContainText(title)

    // Boris finds it in «Моя лента» and comments under it.
    await open(boris, '/my')
    const card = boris.getByTestId('feed-card').filter({ hasText: title })
    await expect(card).toHaveCount(1)
    await press(card.getByTestId('feed-card-date'))
    await boris.waitForURL((url) => url.pathname === path)
    await waitForHydration(boris)
    const comments = boris.getByTestId('comments')
    await comments.getByRole('textbox', { name: 'Текст комментария' }).fill('Спасибо, возьму вторую.')
    const sent = boris.waitForResponse(
      (r) => new URL(r.url()).pathname === '/bff/comments' && r.request().method() === 'POST',
    )
    await press(comments.getByRole('button', { name: 'Отправить' }))
    expect((await sent).ok()).toBe(true)
    const own = comments.getByTestId('comment').filter({ hasText: 'Спасибо, возьму вторую.' })
    await expect(own.getByTestId('comment-author')).toHaveText('Борис')
    await expect(own).not.toHaveAttribute('aria-busy', 'true')
    await expectNoHorizontalScroll(boris)

    // Anna is told: the row leads to the comment under her post.
    await open(page, '/notifications')
    const row = page.getByTestId('notifications-page').getByTestId('notification').first()
    await expect(row).toContainText('Борис')
    await expect(row).toContainText('прокомментировал ваш пост')
    await press(row.getByRole('link').first())
    await page.waitForURL((url) => url.pathname === path)
    await waitForHydration(page)
    const kept = page
      .getByTestId('comments')
      .getByTestId('comment')
      .filter({ hasText: 'Спасибо, возьму вторую.' })
    await expect(kept.getByTestId('comment-author')).toHaveText('Борис')
    await expectNoHorizontalScroll(page)

    await boris.context().close()
  })
})
