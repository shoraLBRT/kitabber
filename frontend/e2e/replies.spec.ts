import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Reply posts (E07-10, ADR-0163) in both profiles against the fake API (e2e/fake-api.mjs, which lists a client's own
// replies only): «Ответить постом» under a post opens the editor with the post as a card at the top, the published
// reply shows that card over its text, and the original's «Ответы (N)» lists the reply. That deleting the original
// leaves the reply with a placeholder and that its author is notified is the backend's (ReplyPostApiTests,
// NotificationGenerationTests); the list's states are in tests/post/replies.spec.ts.

const original = '0195f3a0-0000-7000-8000-0000000000d0'
const originalPath = `/u/anna/${original}`

async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    'x-e2e-client': randomUUID(),
  })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** Opens the post and brings its replies, under the comments, into view: the list is read only then. */
async function openReplies(page: Page) {
  await page.goto(originalPath)
  await waitForHydration(page)
  const replies = page.getByTestId('replies')
  await replies.scrollIntoViewIfNeeded()
  return replies
}

test.use({ actionTimeout: 10_000 })

test.describe('пост-ответ', () => {
  test('ответ постом пишется со страницы поста и появляется в его ответах', async ({ page }) => {
    await signIn(page)
    let replies = await openReplies(page)
    await expect(replies.getByTestId('replies-empty')).toBeVisible()
    await expect(replies.getByTestId('replies-title')).toHaveText('Ответы')

    await press(replies.getByTestId('reply-open'))
    await page.waitForURL((url) => url.pathname === '/write' && url.searchParams.get('reply') === original)
    await waitForHydration(page)
    const target = page.getByTestId('editor-reply-to')
    await expect(target.getByTestId('embedded-post-title')).toHaveText('Персоны и числа')
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Отвечаю постом')
    await expectNoHorizontalScroll(page)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const card = page.getByTestId('post-reply-to').getByTestId('post-block-embedded-post')
    await expect(card.getByTestId('embedded-post-title')).toHaveText('Персоны и числа')
    await expect(card).toHaveAttribute('href', originalPath)
    await expect(page.getByTestId('post')).toContainText('Отвечаю постом')
    await expectNoHorizontalScroll(page)

    replies = await openReplies(page)
    await expect(replies.getByTestId('replies-title')).toHaveText('Ответы (1)')
    const item = replies.getByTestId('reply-item')
    await expect(item).toHaveCount(1)
    await expect(item).toContainText('Отвечаю постом')
    await expectNoHorizontalScroll(page)
  })
})
