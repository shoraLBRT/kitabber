import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The ban of an account (E15-05, FR-MOD, ADR-0171) in both profiles against the fake API (e2e/fake-api.mjs), which
// answers GET /api/v1/moderation/me/restrictions with the bans a test sets for its own client address
// (POST /__restrictions?client=). A general ban shows «Аккаунт ограничен до …: причина» above the content and closes
// «Написать» with an explanation; a messaging ban shows its line and leaves «Написать» open. What a ban refuses is the
// backend's and is tested there (BanApiTests).

const api = 'http://127.0.0.1:3102'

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

function writeButton(page: Page) {
  return isTouch()
    ? page.getByTestId('write-button')
    : page.getByTestId('shell-header').locator('[data-nav="write"]')
}

test.use({ actionTimeout: 10_000 })

test('бан аккаунта: плашка со сроком и причиной, «Написать» закрыта', async ({ page, request }) => {
  const client = newClient()
  const ban = await request.post(`${api}/__restrictions?client=${client}`, {
    data: [
      {
        kind: 'general',
        until: '2030-12-07T12:00:00Z',
        reason: 'spam',
        reasonTitle: 'Спам и обман',
        note: null,
      },
    ],
  })
  expect(ban.ok()).toBe(true)

  await signIn(page, client)

  const banner = page.getByTestId('restriction-banner')
  await expect(banner).toContainText('Аккаунт ограничен до 7 декабря 2030')
  await expect(banner).toContainText('Спам и обман')
  await expect(banner).toContainText('Можно читать')
  await expect(writeButton(page)).toBeDisabled()
  await expect(writeButton(page)).toHaveAttribute('title', /Аккаунт ограничен модерацией/)
})

test('запрет сообщений не закрывает «Написать»', async ({ page, request }) => {
  const client = newClient()
  await request.post(`${api}/__restrictions?client=${client}`, {
    data: [
      { kind: 'messages', until: null, reason: 'abuse', reasonTitle: 'Оскорбления и травля', note: null },
    ],
  })

  await signIn(page, client)

  await expect(page.getByTestId('restriction-banner')).toHaveText(
    /Сообщения закрыты навсегда: Оскорбления и травля/,
  )
  await expect(writeButton(page)).toBeEnabled()
})
