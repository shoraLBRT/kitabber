import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Mentions in comments (E09-11, ADR-0165) in both profiles against the fake API (e2e/fake-api.mjs): `@` and the start of
// a name in the comment form offer the people of the discussion first, a picked one becomes a mention, and the comment
// sent shows it as a link to the blog with its current name. The states of the list are in
// tests/comments/CommentMentions.spec.ts.

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

test.describe('упоминания в комментариях', () => {
  test('подсказка предлагает участников обсуждения первыми, выбранный становится упоминанием', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto(titled)
    await waitForHydration(page)
    const comments = page.getByTestId('comments')
    await press(comments.getByRole('button', { name: 'Комментарий…' }))
    const field = comments.getByTestId('comment-form-text').first()
    await field.pressSequentially('Спасибо, @Бо')

    const list = comments.getByTestId('comment-mentions')
    await expect(list).toHaveAttribute('data-state', 'found')
    const first = list.getByTestId('comment-mention').first()
    await expect(first).toContainText('@Борис')
    await expect(first).toContainText('в обсуждении')
    await expectNoHorizontalScroll(page)

    await field.press('Enter')
    await expect(list).toHaveCount(0)
    await expect(field).toHaveValue('Спасибо, @Борис ')

    await press(comments.getByTestId('comment-form-send').first())
    const link = comments.getByTestId('comment-mention-link').filter({ hasText: '@Борис' }).first()
    await expect(link).toBeVisible()
    await expect(link).toHaveAttribute('href', '/u/boris')
  })
})
