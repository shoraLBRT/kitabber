import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'
import type { Page } from '@playwright/test'

// Freezing and deleting the account in the settings (E03-11) in both profiles, against the fake API (e2e/fake-api.mjs),
// which keeps the state per client address. That a frozen profile is hidden from others, that the account is erased
// after the waiting period and that every module erases its data on account.deleted is tested by the backend
// (AccountLifecycleTests, ClosedProfileApiTests, AccountLifecycleWorkersTests, AccountContentErasureTests).
function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function openAccountSettings(page: Page): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await page.goto('/settings/account')
  await waitForHydration(page)
}

test.describe('заморозка и удаление аккаунта', () => {
  test('аккаунт замораживается и размораживается', async ({ page }) => {
    await openAccountSettings(page)
    const section = page.getByTestId('account-lifecycle')
    await section.scrollIntoViewIfNeeded()
    await expect(section).toContainText('Заморозка скрывает ваш профиль')
    await expectNoHorizontalScroll(page)

    await press(section.getByRole('button', { name: 'Заморозить аккаунт' }))
    const dialog = page.getByRole('dialog', { name: 'Заморозить аккаунт?' })
    await expect(dialog).toBeVisible()
    await press(dialog.getByRole('button', { name: 'Заморозить аккаунт' }))
    await expect(section.getByRole('status')).toHaveText('Аккаунт заморожен.')
    await expect(section).toContainText('Аккаунт заморожен с')

    // The state is the account's: it stays frozen after a reload.
    await page.reload()
    await waitForHydration(page)
    const again = page.getByTestId('account-lifecycle')
    await expect(again).toContainText('Аккаунт заморожен с')
    await press(again.getByRole('button', { name: 'Разморозить' }))
    await expect(again.getByRole('status')).toHaveText('Аккаунт разморожен: профиль снова виден.')
  })

  test('удаление спрашивает, что сделать с постами, и аккаунт можно восстановить', async ({ page }) => {
    await openAccountSettings(page)
    const section = page.getByTestId('account-lifecycle')
    await section.scrollIntoViewIfNeeded()

    await press(section.getByRole('button', { name: 'Удалить аккаунт' }))
    const dialog = page.getByRole('dialog', { name: 'Удалить аккаунт?' })
    await expect(dialog.getByRole('group', { name: 'Что сделать с постами и комментариями' })).toBeVisible()
    await expect(dialog.getByLabel('Оставить без имени автора')).toBeChecked()
    await dialog.getByLabel('Удалить', { exact: true }).check()
    await expectNoHorizontalScroll(page)
    await press(dialog.getByRole('button', { name: 'Удалить аккаунт через 30 дней' }))

    const pending = section.getByTestId('lifecycle-deleting')
    await expect(pending).toContainText('Аккаунт будет удалён')
    await expect(pending).toContainText('Посты и комментарии будут удалены.')
    await expect(section.getByRole('button', { name: 'Заморозить аккаунт' })).toHaveCount(0)

    await press(section.getByRole('button', { name: 'Восстановить аккаунт' }))
    await expect(section.getByRole('status')).toHaveText('Аккаунт восстановлен.')
    await expect(section.getByRole('button', { name: 'Удалить аккаунт' })).toBeVisible()
  })
})
