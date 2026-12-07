import { randomUUID } from 'node:crypto'
import AxeBuilder from '@axe-core/playwright'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// «Отписаться от треда» (E12-08, FR-NOTIFY, ADR-0214) in both profiles against the fake API (e2e/fake-api.mjs, which keeps the
// muted threads per client address): from a notification and from a post, and back. That a muted thread notifies of
// nothing is tested by the backend (NotificationGenerationTests, InstantMailTests).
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

test('из меню уведомления и обратно', async ({ page }) => {
  await signIn(page)
  await page.goto('/notifications')
  await waitForHydration(page)
  const menu = page.getByTestId('notifications-page').getByTestId('notification-menu').first()
  const trigger = menu.getByRole('button', { name: /^Меню уведомления/u })
  await trigger.focus()
  await page.keyboard.press('Enter')
  await expect(menu.getByRole('menuitem')).toHaveText(['Отписаться от треда'])
  await expectNoHorizontalScroll(page)
  expect(
    (await new AxeBuilder({ page }).include('[data-testid="notification-list"]').analyze()).violations,
  ).toEqual([])
  await page.keyboard.press('Enter')
  await expect(page.getByText('Вы отписались от треда')).toBeVisible()

  await page.reload()
  await waitForHydration(page)
  await press(trigger)
  await press(menu.getByRole('menuitem', { name: 'Вернуть уведомления треда' }))
  await expect(page.getByText('снова приходят')).toBeVisible()
})

test('из меню поста и обратно', async ({ page }) => {
  await signIn(page)
  await page.goto('/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni')
  await waitForHydration(page)
  const item = async (name: string) => {
    await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
    return isTouch()
      ? page.getByTestId('post-menu-sheet').getByRole('button', { name })
      : page.getByRole('menuitem', { name })
  }
  await press(await item('Отписаться от треда'))
  await expect(page.getByText('Вы отписались от треда')).toBeVisible()
  await page.reload()
  await waitForHydration(page)
  await press(await item('Вернуть уведомления треда'))
  await expect(page.getByText('снова приходят')).toBeVisible()
})
