import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The list of dialogs (E13-02, FR-MSG, ADR-0202) in both profiles against the fake API (e2e/fake-api.mjs), which keeps
// three dialogs per client address, the latest activity first, two to a page: Борис with two unread messages, Вера with
// one, and Глеб, to whom the account wrote last. «Сообщения» in the left menu (desktop) or the tab (phone) carries the
// unread counter and leads to the list. The order by activity, the unread numbers and who may read a dialog are the
// backend's and are tested there (DialogApiTests).

async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

test.use({ actionTimeout: 10_000 })

test.describe('сообщения', () => {
  test('счётчик непрочитанных в меню, список диалогов по активности с последним сообщением', async ({
    page,
  }) => {
    await signIn(page)

    const item = isTouch()
      ? page.getByTestId('tab-bar').locator('[data-nav="messages"]')
      : page.getByTestId('shell-nav').locator('[data-nav="messages"]')
    await expect(item.getByTestId(isTouch() ? 'tab-badge' : 'nav-badge')).toHaveText('3')
    await press(item)
    await page.waitForURL((url) => url.pathname === '/messages')

    const list = page.getByTestId('messages-page').getByTestId('dialog-list')
    const rows = list.getByTestId('dialog')
    await expect(rows).toHaveCount(2)
    await expect(rows.first()).toContainText('Борис')
    await expect(rows.first().getByTestId('dialog-preview')).toHaveText('Как дела?')
    await expect(rows.first().getByTestId('dialog-unread')).toHaveText('2')
    await press(list.getByTestId('dialogs-more'))
    await expect(rows).toHaveCount(3)
    await expect(rows.nth(1)).toContainText('Вера')
    await expect(rows.nth(2).getByTestId('dialog-preview')).toHaveText('Вы: До встречи')
    await expect(rows.nth(2).getByTestId('dialog-unread')).toHaveCount(0)
    await expectNoHorizontalScroll(page)
  })
})
