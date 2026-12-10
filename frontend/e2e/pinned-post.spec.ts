import { expect, isTouch, press, test, waitForHydration } from './fixtures'
import type { Page } from '@playwright/test'

// The pinned post (E04-07, FR-PROFILE, ADR-0126) in both profiles against the fake API (e2e/fake-api.mjs), which keeps
// the pins per client address: the author pins their published post from its «…» menu, and their blog shows it first
// with «Закреплено». That only the author's published post in their own blog is pinned, and that another pin replaces
// it, is tested by the backend (PinApiTests, PinRulesTests); the menu's items by tests/post/PostMenu.spec.ts.
const shortPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function openMenu(page: Page) {
  await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
  return isTouch()
    ? page.getByRole('dialog', { name: 'Меню поста' }).getByTestId('post-menu-sheet').getByRole('button')
    : page.getByRole('menu', { name: 'Меню поста' }).getByRole('menuitem')
}

test.use({ actionTimeout: 10_000 })

test('автор закрепляет свой пост, и в блоге он первый с пометкой', async ({ page }) => {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')

  await page.goto(shortPost)
  await waitForHydration(page)
  const items = await openMenu(page)
  await expect(items).toHaveText([
    'Редактировать',
    'Закрепить в блоге',
    'История версий',
    'Статистика',
    'Соавтор',
    'Снять с публикации',
    'Отписаться от треда',
    'Удалить',
  ])
  await press(items.nth(1))
  await expect(page.getByText('Пост закреплён в блоге')).toBeVisible()
  await expect(await openMenu(page)).toHaveText([
    'Редактировать',
    'Открепить',
    'История версий',
    'Статистика',
    'Соавтор',
    'Снять с публикации',
    'Отписаться от треда',
    'Удалить',
  ])
  await page.keyboard.press('Escape')

  await press(page.getByTestId('post-author'))
  await page.waitForURL((url) => url.pathname === '/u/anna')
  const first = page.getByTestId('feed-card').first()
  await expect(first.getByTestId('feed-card-pinned')).toHaveText('Закреплено')
  await expect(first).toContainText('Короткий пост без заголовка.')
  await expect(page.getByTestId('feed-card-pinned')).toHaveCount(1)
})
