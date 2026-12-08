import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { box, expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The list of dialogs (E13-02, FR-MSG, ADR-0202) in both profiles against the fake API (e2e/fake-api.mjs), which keeps
// three dialogs per client address, the latest activity first, two to a page: Борис with two unread messages, Вера with
// one, and Глеб, to whom the account wrote last. «Сообщения» in the left menu (desktop) or the tab (phone) carries the
// unread counter and leads to the list. The search (E13-07) finds a person past the first page. The order by activity, the unread numbers and who may read a dialog are the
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

  test('поиск по собеседнику находит диалог дальше первой страницы, очистка возвращает список', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/messages')
    const list = page.getByTestId('dialog-list')
    const rows = list.getByTestId('dialog')
    const field = page.getByRole('searchbox', { name: 'Поиск диалогов по собеседнику' })
    await expect(rows).toHaveCount(2)
    await expect(rows.filter({ hasText: 'Глеб' })).toHaveCount(0)

    // One request for the whole word, though the letters come one by one.
    const asked: (string | null)[] = []
    page.on('request', (request) => {
      const url = new URL(request.url())
      if (url.pathname === '/bff/dialogs') asked.push(url.searchParams.get('q'))
    })
    await press(field)
    await field.pressSequentially('гЛеб')
    await expect(rows).toHaveCount(1)
    await expect(rows).toContainText('Глеб')
    expect(asked).toEqual(['гЛеб'])
    await expect(field).toBeFocused()
    await expect(page.getByTestId('dialogs-found')).toHaveText('Показано диалогов по запросу: 1')
    expect(new URL(page.url()).search).toBe('')
    // A field with smaller letters makes a phone zoom in; the touch target is at least 44 px.
    expect(await field.evaluate((e) => parseFloat(getComputedStyle(e).fontSize))).toBeGreaterThanOrEqual(16)
    expect((await box(field)).height).toBeGreaterThanOrEqual(44)
    await expectNoHorizontalScroll(page)
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme })
      expect(await axeProblems(page)).toEqual([])
    }

    await field.fill('никого')
    await expect(page.getByTestId('dialogs-empty')).toHaveText('По запросу «никого» диалогов нет.')
    await field.fill('')
    await expect(rows).toHaveCount(2)
    await expect(rows.first()).toContainText('Борис')

    await field.fill('@vera')
    await expect(rows).toHaveCount(1)
    await press(rows.getByTestId('dialog-link'))
    await page.waitForURL((url) => /^\/messages\/[0-9a-f-]{36}$/u.test(url.pathname))
    await expect(page.getByTestId('dialog-peer')).toHaveText('Вера')
  })

  test.describe('сбой поиска', () => {
    test.use({ missingResources: ['/bff/dialogs?q=vera'] })

    test('показывает ошибку, «Повторить» ищет то же', async ({ page }) => {
      await signIn(page)
      await page.goto('/messages')
      const rows = page.getByTestId('dialog-list').getByTestId('dialog')
      await expect(rows).toHaveCount(2)
      let broken = true
      await page.route('**/bff/dialogs?q=*', (route) =>
        broken ? route.fulfill({ status: 502, body: '' }) : route.continue(),
      )
      await page.getByTestId('dialogs-search').fill('vera')
      await expect(page.getByTestId('dialogs-error')).toContainText('Не удалось загрузить диалоги')
      broken = false
      await press(page.getByTestId('dialogs-error').getByRole('button', { name: 'Повторить' }))
      await expect(rows).toHaveCount(1)
      await expect(rows).toContainText('Вера')
    })
  })
})
