import type { Page } from '@playwright/test'
import { axeProblems, mouseOnly, tabWalk } from './accessibility'
import { expect, test, waitForHydration } from './fixtures'

// The key screens for people with a keyboard or a screen reader (E02-11, docs/spec.md: WCAG 2.1 AA) in both profiles,
// against the fake API (e2e/fake-api.mjs). Each screen is opened once, with something on it, and must have: no violation
// of the WCAG 2.1 A and AA rules of axe, with the contrast in both themes; nothing that only the mouse can press; and a
// walk with Tab that comes to every control and shows where it is. A new screen is a line here. Windows, menus and the
// scenarios themselves are in e2e/keyboard.spec.ts; the sign-in window is in e2e/auth-window.spec.ts. axe finds only
// part of the problems: how a real screen reader reads the pages is checked by hand.

interface Screen {
  name: string
  path: string
  /** The test id of what the screen is about: an empty or a failed page must not pass for it. */
  shows: string
  guest?: boolean
}

const post = (end: string) => `/u/anna/0195f3a0-0000-7000-8000-0000000000${end}`

const screens: Screen[] = [
  { name: 'главная гостя', path: '/', shows: 'quick-post-guest', guest: true },
  { name: '«Популярное»', path: '/popular', shows: 'feed-card' },
  { name: 'вход', path: '/login', shows: 'sign-in', guest: true },
  { name: 'регистрация', path: '/register', shows: 'registration', guest: true },
  { name: 'отписка от писем', path: '/unsubscribe?token=digest-axe', shows: 'unsubscribe', guest: true },
  { name: 'правила', path: '/rules', shows: 'static-page-body', guest: true },
  { name: 'страница не найдена', path: '/net-takoj-stranicy', shows: 'not-found-page', guest: true },
  { name: 'меню', path: '/menu', shows: 'menu-screen' },
  { name: 'лента', path: '/new', shows: 'feed-card' },
  { name: 'пост с комментариями', path: `${post('c1')}-privet-mir`, shows: 'comment' },
  {
    name: 'ветка комментариев',
    path: `${post('c1')}-privet-mir/comments/0195f3a0-0000-7000-8000-000000d00001`,
    shows: 'comment',
  },
  { name: 'пост с фото и галереей', path: post('ca'), shows: 'post-gallery-open' },
  { name: 'пост с кодом', path: post('cb'), shows: 'post-blocks' },
  { name: 'пост с таблицей', path: post('cf'), shows: 'post-blocks' },
  { name: 'пост с оглавлением', path: post('e9'), shows: 'post-blocks' },
  { name: 'пост с опросом', path: '/u/boris/0195f3a0-0000-7000-8000-0000000000cc', shows: 'poll-vote' },
  {
    name: 'пост с рекомендациями',
    path: '/u/boris/0195f3a0-0000-7000-8000-0000000002c0',
    shows: 'recommendations',
  },
  { name: 'чужой блог', path: '/u/boris', shows: 'subscribe-button' },
  { name: 'свой блог', path: '/u/anna', shows: 'feed-card' },
  { name: 'комментарии блога', path: '/u/anna/comments', shows: 'blog' },
  { name: 'тема', path: '/books', shows: 'topic-title' },
  { name: 'каталог тем', path: '/topics', shows: 'topic-card' },
  {
    name: 'управление темой',
    path: '/topics/0195f3a0-0000-7000-8000-0000000000b5/manage',
    shows: 'topic-management',
  },
  { name: 'рейтинг', path: '/rating', shows: 'blog-rating' },
  { name: 'темы в рейтинге', path: '/rating/topics?order=activity', shows: 'rated-topic' },
  { name: 'рекомендованные посты', path: '/rating/posts', shows: 'recommended-post' },
  { name: 'результаты поиска', path: '/rating?q=книг', shows: 'search-results' },
  { name: 'редактор', path: '/write', shows: 'editor-title' },
  { name: 'черновики', path: '/drafts', shows: 'drafts' },
  { name: 'закладки', path: '/bookmarks', shows: 'bookmarked-post' },
  { name: 'подписки', path: '/subscriptions', shows: 'own-subscriptions' },
  { name: 'уведомления', path: '/notifications', shows: 'notification-list' },
  { name: 'сообщения', path: '/messages', shows: 'dialog-link' },
  { name: 'диалог', path: '/messages/0195f3a0-0000-7000-8000-00000000d001', shows: 'dialog-message' },
  { name: 'новый диалог', path: '/messages/with/boris', shows: 'dialog-empty' },
  { name: 'обжалование', path: '/appeals', shows: 'appealable' },
  { name: 'основные настройки', path: '/settings/general', shows: 'general-settings' },
  { name: 'настройки аккаунта', path: '/settings/account', shows: 'password-change' },
  { name: 'настройки блога', path: '/settings/blog', shows: 'avatar-file' },
  { name: 'настройки лент', path: '/settings/feeds', shows: 'feed-settings' },
  { name: 'настройки уведомлений', path: '/settings/notifications', shows: 'notification-settings' },
  { name: 'настройки приватности', path: '/settings/privacy', shows: 'profile-privacy' },
]

// Pressed with the mouse, while the keyboard has another way to the same thing.
const otherWays = [
  // The click belongs to the links in the text, which are links for the keyboard too.
  'post-blocks',
  // Escape and «Закрыть».
  'editor-backdrop',
  // The hidden file fields: the visible button beside each opens it.
  'avatar-file',
  'blog-cover-file',
]
// The places for writing drawn without a box: the caret in them shows the focus (WCAG 2.4.7 names it as enough).
const caretOnly = [
  '[data-testid="quick-post-text"]',
  '[data-testid="editor-title"]',
  '.ce-block [contenteditable]',
]

async function signIn(page: Page): Promise<void> {
  // A client of its own: the fake API keeps what is read and written per address.
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

// The browser logs the answer 404 of the page that is not there.
test.use({ missingResources: ['/net-takoj-stranicy'] })

for (const { name, path, shows, guest } of screens) {
  test(`доступность экрана: ${name}`, async ({ page }) => {
    if (!guest) await signIn(page)
    await page.goto(path)
    await waitForHydration(page)
    await expect(page.getByTestId(shows).first()).toBeAttached()
    // What loads when it comes into view (reposts and answers under a post) loads too.
    await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight))
    await expect(page.locator('main [aria-busy="true"]')).toHaveCount(0)
    await page.evaluate(() => window.scrollTo(0, 0))
    await expect(page.locator('h1')).toHaveCount(1)

    expect(await axeProblems(page), 'axe').toEqual([])
    expect(await mouseOnly(page, otherWays), 'only for the mouse').toEqual([])
    expect(await tabWalk(page, caretOnly), 'the walk with Tab').toEqual([])
  })
}

// A toast on the screen is part of the page too (#658): the live region wraps its list, so axe finds nothing while it
// is visible.
test('доступность экрана с тостом', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
  await page.addInitScript(() => {
    delete (Navigator.prototype as { share?: unknown }).share
  })
  await page.goto(`${post('c1')}-privet-mir`)
  await waitForHydration(page)
  await page
    .getByRole('toolbar', { name: 'Действия с постом' })
    .getByRole('button', { name: 'Поделиться' })
    .click()
  await page
    .getByRole('menu', { name: 'Поделиться' })
    .getByRole('menuitem', { name: 'Скопировать ссылку' })
    .click()
  await expect(page.getByTestId('toasts-polite').getByRole('listitem')).toContainText(['Ссылка скопирована'])
  // A hovered toast waits, so it is still there when axe has looked at both themes.
  await page.getByTestId('toasts-polite').getByRole('listitem').hover()

  expect(await axeProblems(page), 'axe').toEqual([])
  await expect(page.getByTestId('toasts-polite').getByRole('listitem')).toHaveCount(1)
})
