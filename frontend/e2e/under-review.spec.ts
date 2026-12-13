import type { Locator, Page } from '@playwright/test'
import {
  endSession,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  press,
  test,
  waitForHydration,
} from './fixtures'

// The mark «на проверке» (E15-23a, ADR-0183) in both profiles against the fake API (e2e/fake-api.mjs), which holds
// posts and comments for one client address (POST /__held?client=) and answers a comment with «bit.ly» held: Анна sees
// her held post and comments marked, a guest at the same address does not, and the mark goes once nothing is held (a
// moderator approved). Which content is held and that only its author is told is tested by the backend
// (AntispamApiTests).

const api = 'http://127.0.0.1:3102'
const anna = '0195f3a0-0000-7000-8000-000000000001'
const postId = '0195f3a0-0000-7000-8000-0000000000c2'
const short = `/u/anna/${postId}`

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page, client: string): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** Writes a comment under the post, opening the folded field «Комментарий…» first when it is folded. */
async function write(comments: Locator, text: string): Promise<void> {
  const field = comments.getByRole('textbox', { name: 'Текст комментария' })
  const folded = comments.getByRole('button', { name: 'Комментарий…' })
  await expect(field.or(folded).first()).toBeVisible()
  if (await folded.isVisible()) await press(folded)
  await field.fill(text)
  await press(comments.getByRole('button', { name: 'Отправить' }))
  await expect(comments.getByTestId('comment').filter({ hasText: text })).toBeVisible()
}

const heldComment = {
  id: '0195f3a0-0000-7000-8000-00000000e549',
  postId,
  parentId: null,
  depth: 1,
  kind: 'native',
  authorAccountId: anna,
  guest: null,
  text: 'Ждёт модератора',
  createdAt: '2026-11-30T10:00:00Z',
  editedAt: null,
  editableUntil: null,
  deleted: false,
  replies: 0,
  authorBlocked: false,
  attachments: [],
  mentions: {},
  pinned: false,
  underReview: true,
}

test.use({ actionTimeout: 10_000 })

test('автор видит «на проверке» у задержанного поста и комментария, гость — нет', async ({
  page,
  request,
}) => {
  const client = newClient()
  const held = await request.post(`${api}/__held?client=${client}`, {
    data: { posts: [postId], comments: [heldComment] },
  })
  expect(held.ok()).toBe(true)

  await signIn(page, client)
  await page.goto(short)
  await waitForHydration(page)
  await expect(page.getByTestId('post-under-review')).toHaveText('на проверке')

  const comments = page.getByTestId('comments')
  const waiting = comments.getByTestId('comment').filter({ hasText: 'Ждёт модератора' })
  await expect(waiting.getByTestId('comment-under-review')).toHaveText('На проверке')
  // Until a moderator decides it takes no reply and has no menu.
  await expect(waiting.getByRole('button', { name: 'Ответить' })).toHaveCount(0)
  await expect(waiting.getByRole('button', { name: 'Меню комментария' })).toHaveCount(0)

  // A comment the antispam holds when written comes back marked; an ordinary one does not.
  await write(comments, 'Скидки тут: bit.ly/abc')
  const sent = comments.getByTestId('comment').filter({ hasText: 'Скидки тут' })
  await expect(sent.getByTestId('comment-under-review')).toHaveText('На проверке')
  const plain = 'Обычный комментарий'
  await write(comments, plain)
  await expect(comments.getByTestId('comment').filter({ hasText: plain })).toBeVisible()
  await expect(comments.getByTestId('comment-under-review')).toHaveCount(2)
  await expectNoHorizontalScroll(page)

  // A guest at the same address: the post and the comments without the mark, the held comment not there.
  await endSession(page)
  await page.reload()
  await waitForHydration(page)
  await expect(page.getByTestId('post-date')).toBeVisible()
  await expect(page.getByTestId('post-under-review')).toHaveCount(0)
  await expect(page.getByTestId('comment-under-review')).toHaveCount(0)
  await expect(page.getByTestId('comment').filter({ hasText: 'Ждёт модератора' })).toHaveCount(0)
})

test('после одобрения пометка пропадает', async ({ page, request }) => {
  const client = newClient()
  await request.post(`${api}/__held?client=${client}`, { data: { posts: [postId], comments: [heldComment] } })
  await signIn(page, client)
  await page.goto(short)
  await waitForHydration(page)
  await expect(page.getByTestId('post-under-review')).toBeVisible()

  await request.post(`${api}/__held?client=${client}`, { data: { posts: [], comments: [] } })
  await page.reload()
  await waitForHydration(page)
  await expect(page.getByTestId('post-date')).toBeVisible()
  await expect(page.getByTestId('post-under-review')).toHaveCount(0)
  await expect(page.getByTestId('comment-under-review')).toHaveCount(0)
})

// Premoderation of the first posts of a new account (E15-09, ADR-0188): the author reads the post with the note, anyone
// else does not find it until a moderator approves it.
test.describe('премодерация', () => {
  // A guest does not find the post: the page loads with 404.
  test.use({ missingResources: [short] })

  test('пост на премодерации виден только автору с пояснением', async ({ page, request }) => {
    const client = newClient()
    await request.post(`${api}/__held?client=${client}`, {
      data: { posts: [], comments: [], premoderated: [postId] },
    })
    await signIn(page, client)
    await page.goto(short)
    await waitForHydration(page)
    await expect(page.getByTestId('post-under-review')).toHaveText('на проверке')
    await expect(page.getByTestId('post-premoderation')).toContainText(
      'Первые посты новых авторов выходят после проверки модератором',
    )
    await expect(page.getByTestId('post-date')).toBeVisible()
    await expectNoHorizontalScroll(page)

    await endSession(page)
    await page.reload()
    await expect(page.getByTestId('post-not-found')).toContainText('Пост не найден')

    // Approved: everyone reads it, with no note.
    await request.post(`${api}/__held?client=${client}`, { data: { posts: [], comments: [] } })
    await page.reload()
    await waitForHydration(page)
    await expect(page.getByTestId('post-date')).toBeVisible()
    await expect(page.getByTestId('post-premoderation')).toHaveCount(0)
    await expect(page.getByTestId('post-under-review')).toHaveCount(0)
  })
})
