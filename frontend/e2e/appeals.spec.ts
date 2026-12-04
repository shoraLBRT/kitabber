import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The appeal of a moderator's decision (E15-21, FR-MOD, ADR-0192) in both profiles against the fake API
// (e2e/fake-api.mjs), which answers the signed-in account with one sanction of its post and keeps its appeal per client
// address. The page shows the decision with its reason and the point of the rules, an empty appeal is refused before
// it is sent, and an appeal sent waits for another moderator, also after a reload. Who decides and what the outcome
// does is tested by the backend (AppealApiTests) and in the admin panel (admin/e2e/appeals.spec.ts).

async function signIn(page: Page, client: string): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

test.use({ actionTimeout: 10_000 })

test('обжалование: решение с причиной, одно обжалование ждёт другого модератора', async ({ page }) => {
  await signIn(page, newClient())
  await page.goto('/appeals')
  await waitForHydration(page)

  const item = page.getByTestId('appealable')
  await expect(item).toContainText('Пост снят с публикации')
  await expect(item).toContainText('Причина: Спам и обман (пункт 4 правил). Реклама')

  await press(item.getByTestId('appeal-file'))
  await expect(item).toContainText('Напишите, почему решение неверно.')

  await item.getByRole('textbox', { name: 'Почему решение неверно' }).fill('Это обзор, а не реклама')
  await press(item.getByTestId('appeal-file'))
  await expect(item.getByTestId('appeal-pending')).toContainText('рассматривает другой модератор')
  await expect(item.getByTestId('appeal-file')).toHaveCount(0)

  await page.reload()
  await waitForHydration(page)
  await expect(page.getByTestId('appeal-pending')).toBeVisible()
})
