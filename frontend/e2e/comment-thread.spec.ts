import type { Locator, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Deleting a thread (E09-13, FR-COMMENT, ADR-0184) in both profiles against the fake API (e2e/fake-api.mjs): Анна wrote
// the titled post and deletes Борис's «Вторая ветка» with its replies from the comment's «…» menu, after a confirmation
// that can be cancelled; the thread leaves the page and the others stay. That only the post's author deletes a thread,
// the moderators' journal and the notifications of the comments' authors are tested by the backend
// (CommentThreadApiTests, CommentThreadDeletedWorkersTests); the menu's items by tests/comments/CommentThread.spec.ts.

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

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

test('автор поста удаляет ветку с ответами после подтверждения', async ({ page }) => {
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
  await expect(threads).toHaveText(['Вторая ветка', 'Первый уровень', 'Комментарий из обсуждения канала'])
  const second = thread(comments, 'Вторая ветка')

  // Cancelled: nothing changes.
  await press((await openMenu(page, second)).filter({ hasText: 'Удалить ветку' }))
  const dialog = page.getByRole('dialog', { name: 'Удалить ветку?' })
  await expect(dialog).toContainText('Комментарий и все ответы на него пропадут без следа.')
  await expectNoHorizontalScroll(page)
  await press(dialog.getByRole('button', { name: 'Отмена' }))
  await expect(dialog).toBeHidden()
  await expect(threads).toHaveCount(3)

  await press((await openMenu(page, second)).filter({ hasText: 'Удалить ветку' }))
  await press(page.getByTestId('comment-thread-delete-confirm'))
  await expect(page.getByText('Ветка удалена')).toBeVisible()
  await expect(threads).toHaveText(['Первый уровень', 'Комментарий из обсуждения канала'])
  await expect(comments.getByText('Ещё ответ во второй ветке')).toHaveCount(0)
  await expectNoHorizontalScroll(page)
})
