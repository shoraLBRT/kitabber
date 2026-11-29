import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The list of those who reacted (E10-04, FR-REACT, ADR-0129) in both profiles against the fake API (e2e/fake-api.mjs):
// the total after a row of reactions opens the list in a dialog (a bottom sheet on a phone), the rows come page by page
// with a cursor, the person's own reaction is among them, and a comment has its own list. The order, the cursor and the
// rule of hidden profiles are tested by the backend (ReactorListApiTests); the states by tests/reactions.

const inTopic = '/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni'
const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

async function asOwnClient(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

test.use({ actionTimeout: 10_000 })

test.describe('список оценивших', () => {
  test.beforeEach(async ({ page }) => asOwnClient(page))

  test('счётчик поста открывает список, и он подгружается по курсору', async ({ page }) => {
    await page.goto(inTopic)
    await waitForHydration(page)
    const total = page.getByTestId('post-like-reactors')
    await expect(total).toHaveText('3')
    await press(total)

    const dialog = page.getByRole('dialog', { name: 'Оценили' })
    const rows = dialog.getByTestId('reactor-card')
    await expect(rows).toHaveCount(2)
    await expect(rows.first()).toContainText('Оценивший 1')
    await expect(rows.first().getByRole('link')).toHaveAttribute('href', '/u/liker1')
    await expect(rows.first().getByTestId('reactor-card-kind')).toHaveAttribute('data-kind', 'like')
    await press(dialog.getByTestId('reactor-list-more'))
    await expect(rows).toHaveCount(3)
    await expect(dialog.getByTestId('reactor-list-more')).toHaveCount(0)
    await expectNoHorizontalScroll(page)
  })

  test('своя реакция появляется в списке первой', async ({ page }) => {
    await signIn(page)
    await page.goto(inTopic)
    await waitForHydration(page)
    await press(page.getByTestId('post-like'))
    const total = page.getByTestId('post-like-reactors')
    await expect(total).toHaveText('4')
    await press(total)

    const rows = page.getByRole('dialog', { name: 'Оценили' }).getByTestId('reactor-card')
    await expect(rows).toHaveCount(2)
    await expect(rows.nth(1)).toContainText('Оценивший 1')
    await expect(rows.first()).not.toContainText('Оценивший')
  })

  test('у комментария свой список', async ({ page }) => {
    await page.goto(titled)
    await waitForHydration(page)
    const second = page
      .getByTestId('comments')
      .locator('[data-testid="comment"][aria-level="1"]')
      .filter({ hasText: 'Вторая ветка' })
      .first()
    const total = second.locator(':scope > .comment__actions').getByTestId('comment-like-reactors')
    await expect(total).toHaveText('2')
    await press(total)

    const dialog = page.getByRole('dialog', { name: 'Оценили' })
    await expect(dialog.getByTestId('reactor-card')).toHaveCount(2)
    await expect(dialog.getByTestId('reactor-list-more')).toHaveCount(0)
    await expectNoHorizontalScroll(page)
  })
})
