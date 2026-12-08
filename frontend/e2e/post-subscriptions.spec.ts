import type { Locator, Page } from '@playwright/test'
import { axeProblems, tabTo } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// «Подписаться» on the feed cards and in a post's header (E11-03a, FR-SUB, ADR-0227) in both profiles against the fake
// API (subscriptions are kept per client address): the same state as in the header of the topic's page, both ways; one
// read for all cards; a guest's press opens the sign-in window and the subscription is then made by itself; none on
// one's own blog; a failure puts the state back. The store's own rules are in tests/blog/post-subscriptions.spec.ts.

const inTopic = '/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni'
// In a blog, with few comments: axe goes through the whole page.
const inBlog = '/u/boris/0195f3a0-0000-7000-8000-0000000000cc'
const own = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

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

/** Presses the button and waits for the server's answer: the page shows the change before it. */
async function pressAndWait(page: Page, button: Locator): Promise<void> {
  const answered = page.waitForResponse((r) => new URL(r.url()).pathname === '/bff/subscription')
  await press(button)
  await answered
}

const card = (page: Page, title: string) => page.getByTestId('feed-card').filter({ hasText: title })
const cardButton = (page: Page, title = 'Книги осени') => card(page, title).getByTestId('feed-card-subscribe')

const buttons = [
  ['на карточке', '/new', (page: Page) => cardButton(page)],
  ['в шапке поста', inTopic, (page: Page) => page.getByTestId('post-subscribe')],
] as const

async function signInFromWindow(page: Page, path: string): Promise<void> {
  const dialog = page.getByRole('dialog', { name: 'Вход' })
  await dialog.getByLabel('Почта').fill('reader@example.com')
  await dialog.getByLabel('Пароль').fill('secret-1')
  const callback = page.waitForRequest((request) => new URL(request.url()).pathname === '/auth/callback')
  await press(dialog.getByRole('button', { name: 'Войти', exact: true }))
  await callback
  await page.waitForURL((url) => url.pathname === path)
  await waitForHydration(page)
}

test.use({ actionTimeout: 10_000 })

test.describe('подписка с поста', () => {
  test.beforeEach(async ({ page }) => {
    const octet = () => Math.floor(Math.random() * 254) + 1
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  })

  test('кнопка карточки, шапки поста и шапки темы показывают одно состояние', async ({ page }) => {
    await signIn(page)
    const reads: string[] = []
    page.on('request', (request) => {
      // The home page left a moment ago may still be reading its own.
      if (
        new URL(request.url()).pathname === '/bff/subscription-marks' &&
        request.headers().referer?.endsWith('/new')
      )
        reads.push(request.url())
    })
    await open(page, '/new')
    const onCard = cardButton(page)
    await expect(onCard).toHaveAccessibleName('Подписаться на «Книги»')
    expect(reads).toHaveLength(1)
    await pressAndWait(page, onCard)
    await expect(onCard).toHaveText('Вы подписаны')
    await expect(onCard).toHaveAttribute('aria-pressed', 'true')
    await expectNoHorizontalScroll(page)

    // To the topic without a reload: its header agrees, and its cards leave the button to the header.
    await press(card(page, 'Книги осени').getByTestId('feed-card-topic'))
    const header = page.getByTestId('subscribe-button')
    await expect(header).toHaveText('Вы подписаны')
    await expect(page.getByTestId('subscriber-count')).toHaveText('42 подписчика')
    await expect(card(page, 'Книги осени')).toBeVisible()
    await expect(page.getByTestId('feed-card-subscribe')).toHaveCount(0)

    // Unsubscribed in the header: the post's header and the card agree.
    await pressAndWait(page, header)
    await press(card(page, 'Книги осени').getByTestId('feed-card-title'))
    const onPost = page.getByTestId('post-subscribe')
    await expect(onPost).toHaveAccessibleName('Подписаться на «Книги»')
    await pressAndWait(page, onPost)
    await expect(onPost).toHaveText('Вы подписаны')
    await expectNoHorizontalScroll(page)

    await page.reload()
    await waitForHydration(page)
    await expect(onPost).toHaveAttribute('aria-pressed', 'true')
    await open(page, '/new')
    await expect(onCard).toHaveAttribute('aria-pressed', 'true')
  })

  for (const [where, path, button] of buttons)
    test(`гость нажимает «Подписаться» ${where}, входит и подписка оформляется сама`, async ({ page }) => {
      await open(page, path)
      await press(button(page))
      await expect(page.getByRole('dialog', { name: 'Вход' })).toBeVisible()
      await signInFromWindow(page, path)
      await expect(button(page)).toHaveText('Вы подписаны')
      await expect(button(page)).not.toHaveAttribute('aria-disabled', 'true')
      await open(page, '/books')
      await expect(page.getByTestId('subscribe-button')).toHaveText('Вы подписаны')
      await expect(page.getByTestId('subscriber-count')).toHaveText('42 подписчика')
    })

  test('на своём блоге кнопки нет ни на карточке, ни в шапке поста', async ({ page }) => {
    await signIn(page)
    await open(page, '/new')
    await expect(cardButton(page)).toBeVisible()
    await expect(cardButton(page, 'Привет, мир')).toHaveCount(0)
    await open(page, own)
    await expect(page.getByTestId('post-header')).toBeVisible()
    await expect(page.getByTestId('post-subscribe')).toHaveCount(0)
  })

  test('сбой возвращает кнопку и показывает тост', async ({ page }) => {
    await signIn(page)
    await page.route('**/bff/subscription', (route) => route.fulfill({ json: { status: 'error' } }))
    await open(page, '/new')
    await press(cardButton(page))
    await expect(page.getByText('Не удалось изменить подписку. Попробуйте ещё раз.')).toBeVisible()
    await expect(cardButton(page)).toHaveText('Подписаться')
  })

  for (const [where, path, button] of buttons)
    test(`${where}: с клавиатуры кнопка не теряет фокус, axe не находит ошибок`, async ({ page }) => {
      await signIn(page)
      await open(page, path === inTopic ? inBlog : path)
      await expect(button(page)).toHaveText('Подписаться')
      await tabTo(page, button(page))
      await page.keyboard.press('Enter')
      await expect(button(page)).toHaveText('Вы подписаны')
      await expect(button(page)).toBeFocused()
      await expect(button(page)).not.toHaveAttribute('aria-disabled', 'true')
      expect(await axeProblems(page)).toEqual([])
    })
})
