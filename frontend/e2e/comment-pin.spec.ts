import type { Locator, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The pinned comment (E09-12, FR-COMMENT, ADR-0167) in both profiles against the fake API (e2e/fake-api.mjs), which
// keeps the pins per client address: Анна wrote the titled post, pins a comment under it from its «…» menu, and the
// comment comes first in either order with «Закреплено автором»; «Открепить» takes the pin off. That only the post's
// author pins, only a comment under the post itself, and that a new pin replaces the old, is tested by the backend
// (CommentPinApiTests, CommentPinTests); a guest's menu without «Закрепить» by e2e/comment-edit.spec.ts.

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const popular = ['Вторая ветка', 'Первый уровень', 'Комментарий из обсуждения канала']
const pinnedPopular = ['Первый уровень', 'Вторая ветка', 'Комментарий из обсуждения канала']
const pinnedNewest = ['Первый уровень', 'Комментарий из обсуждения канала', 'Вторая ветка']

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

/** The comment of the first level with this text, not one of its replies. */
const thread = (comments: Locator, text: string) =>
  comments.locator('[data-testid="comment"][aria-level="1"]').filter({ hasText: text }).first()

/** Opens the comment's menu and gives its items: the menu items on a wide screen, the buttons of the sheet on a phone. */
async function openMenu(page: Page, comment: Locator) {
  await press(comment.locator(':scope > .comment__head').getByRole('button', { name: 'Меню комментария' }))
  return isTouch()
    ? page
        .getByRole('dialog', { name: 'Меню комментария' })
        .getByTestId('comment-menu-sheet')
        .getByRole('button')
    : page.getByRole('menu', { name: 'Меню комментария' }).getByRole('menuitem')
}

test.use({ actionTimeout: 10_000 })

test('автор поста закрепляет комментарий: он первый с пометкой в любом порядке и открепляется', async ({
  page,
}) => {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')

  await page.goto(titled)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  const threads = comments.getByTestId('comment-tree').locator(':scope > li > [data-testid="comment-text"]')
  const switcher = comments.getByRole('group', { name: 'Порядок комментариев' })
  await expect(threads).toHaveText(popular)
  await expect(comments.getByTestId('comment-pinned')).toHaveCount(0)

  const first = thread(comments, 'Первый уровень')
  await press((await openMenu(page, first)).filter({ hasText: 'Закрепить' }))
  await expect(page.getByText('Комментарий закреплён')).toBeVisible()
  await expect(threads).toHaveText(pinnedPopular)
  await expect(first.locator(':scope > .comment__head').getByTestId('comment-pinned')).toHaveText(
    'Закреплено автором',
  )
  await expect(comments.getByTestId('comment-pinned')).toHaveCount(1)
  await expectNoHorizontalScroll(page)

  // The server reads the tree again in the other order: the pinned thread stays first.
  await press(switcher.getByRole('button', { name: 'По дате' }))
  await expect(threads).toHaveText(pinnedNewest)
  await expect(comments.getByTestId('comment-pinned')).toHaveCount(1)

  await press((await openMenu(page, first)).filter({ hasText: 'Открепить' }))
  await expect(page.getByText('Комментарий откреплён')).toBeVisible()
  await expect(comments.getByTestId('comment-pinned')).toHaveCount(0)
  await press(switcher.getByRole('button', { name: 'Популярные' }))
  await expect(threads).toHaveText(popular)
})
