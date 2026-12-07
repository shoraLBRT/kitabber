import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// The table «событие × канал» (E12-05, FR-NOTIFY, ADR-0212) in both profiles against the fake API (e2e/fake-api.mjs,
// which keeps the choices per client address). That a type turned off is not delivered through its channel is tested by
// the backend (WebPushWorkersTests, NotificationSettingsApiTests).
async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({
    'x-fake-account': randomUUID(),
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
  })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

test.use({ actionTimeout: 10_000 })

test.describe('настройки уведомлений', () => {
  test('выбор сохраняется сразу и остаётся после перезагрузки', async ({ page }) => {
    await signIn(page)
    await page.goto('/notifications')
    await waitForHydration(page)
    await press(page.getByTestId('notifications-page').getByRole('link', { name: 'Настроить' }))
    await page.waitForURL((url) => url.pathname === '/settings/notifications')

    const table = page.getByRole('table', { name: 'О чём сообщать' })
    await expect(table.getByRole('columnheader')).toHaveText(['Событие', 'Сайт', 'Push', 'Почта'])
    const site = table.getByRole('checkbox', { name: 'Реакции на мои посты и комментарии Сайт' })
    const push = table.getByRole('checkbox', { name: 'Реакции на мои посты и комментарии Push' })
    await expect(site).toBeChecked()
    await expect(push).not.toBeChecked()
    await expect(table.getByRole('checkbox', { name: /^Решения модерации.*Сайт$/u })).toBeDisabled()
    await expectNoHorizontalScroll(page)

    await press(site)
    await expect(page.getByText('Изменения сохранены')).toBeVisible()
    await expect(site).not.toBeChecked()

    await page.reload()
    await waitForHydration(page)
    await expect(site).not.toBeChecked()
    await expect(push).not.toBeChecked()
    await expect(table.getByRole('checkbox', { name: /^Упоминания.*Сайт$/u })).toBeChecked()
  })

  // E12-07, ADR-0213: the letters themselves are tested by the backend (InstantMailTests, DigestMailTests).
  test('подборка недели выключена, приходит только по почте и включается галочкой', async ({ page }) => {
    await signIn(page)
    await page.goto('/settings/notifications')
    await waitForHydration(page)

    const digest = page.getByTestId('notify-digest')
    await expect(digest.getByRole('checkbox')).toHaveCount(1)
    const mail = digest.getByRole('checkbox', { name: 'Подборка постов недели Почта' })
    await expect(mail).not.toBeChecked()
    await expect(page.getByTestId('notify-mentions-mail')).toBeChecked()

    await press(mail)
    await expect(page.getByText('Изменения сохранены')).toBeVisible()
    await page.reload()
    await waitForHydration(page)
    await expect(mail).toBeChecked()
    await expectNoHorizontalScroll(page)
  })

  test.describe('сбой', () => {
    // The refused requests reach the browser as 502, which the browser logs.
    test.use({ missingResources: ['/bff/notifications/settings'] })

    test('несохранённый выбор возвращается, непрочитанные настройки предлагают «Повторить»', async ({
      page,
    }) => {
      await signIn(page)
      let broken = true
      await page.route('**/bff/notifications/settings', (route) =>
        broken ? route.fulfill({ status: 502, body: '' }) : route.continue(),
      )
      await page.goto('/settings/notifications')
      await waitForHydration(page)
      const section = page.getByTestId('notification-settings')
      await expect(section.getByTestId('notify-error')).toBeVisible()

      broken = false
      await press(section.getByRole('button', { name: 'Повторить' }))
      const site = section.getByTestId('notify-mentions-site')
      await expect(site).toBeChecked()

      broken = true
      await press(site)
      await expect(page.getByText('Не удалось сохранить. Попробуйте ещё раз.')).toBeVisible()
      await expect(site).toBeChecked()
    })
  })
})
