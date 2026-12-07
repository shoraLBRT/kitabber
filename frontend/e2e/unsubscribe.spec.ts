import { randomUUID } from 'node:crypto'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// The unsubscribe link of the mails (E12-08, FR-NOTIFY, ADR-0214) in both profiles against the fake API (e2e/fake-api.mjs), as
// a guest: opening it changes nothing, the button does, and it can be undone; a mail provider's one-click POST (RFC 8058)
// at the same address. The token and what it turns off are tested by the backend (UnsubscribeTokensTests, UnsubscribeApiTests).
test.use({ actionTimeout: 10_000 })

const address = (list: string) => `/unsubscribe?token=${list}-${randomUUID()}`

test.describe('отписка от писем', () => {
  test('гость отписывается кнопкой и возвращает письма', async ({ page }) => {
    const link = address('notifications')
    const response = await page.goto(link)
    expect(response?.headers()['referrer-policy']).toBe('no-referrer')
    expect(response?.headers()['cache-control']).toContain('no-store')
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', /noindex/)
    await waitForHydration(page)
    await expect(page.getByText('Больше не присылать письма об уведомлениях?')).toBeVisible()
    await expectNoHorizontalScroll(page)

    // Opened again, as a scanner of mail would: still subscribed.
    await page.reload()
    await waitForHydration(page)
    await press(page.getByRole('button', { name: 'Отписаться' }))
    await expect(page.getByText('Письма об уведомлениях отключены.')).toBeVisible()
    await expect(page.getByRole('link', { name: 'Настроить уведомления' })).toHaveAttribute(
      'href',
      '/settings/notifications',
    )
    await press(page.getByRole('button', { name: 'Вернуть письма' }))
    await expect(page.getByText('Письма об уведомлениях снова приходят.')).toBeVisible()
  })

  test('с клавиатуры', async ({ page }) => {
    await page.goto(address('digest'))
    await waitForHydration(page)
    await page.getByRole('button', { name: 'Отписаться' }).focus()
    await page.keyboard.press('Enter')
    await expect(page.getByText('Подборка постов недели отключена.')).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Отписка от писем' })).toBeFocused()
    await page.keyboard.press('Tab')
    await expect(page.getByRole('button', { name: 'Вернуть письма' })).toBeFocused()
  })

  test('почтовый сервис отписывает одним запросом без cookie', async ({ page, playwright, baseURL }) => {
    const link = address('digest')
    const provider = await playwright.request.newContext({ baseURL })
    const answer = await provider.post(link, { form: { 'List-Unsubscribe': 'One-Click' } })
    expect(answer.ok()).toBe(true)
    expect((await provider.post('/unsubscribe?token=forged')).status()).toBe(404)
    expect((await provider.post('/unsubscribe')).status()).toBe(404)
    await provider.dispose()

    await page.goto(link)
    await waitForHydration(page)
    await expect(page.getByText('Подборка постов недели отключена.')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Отписаться' })).toHaveCount(0)
  })

  test.describe('чужая ссылка', () => {
    // The refused check reaches the browser as 404, which the browser logs.
    test.use({ missingResources: ['/api/v1/notifications/unsubscribe/check'] })

    test('ведёт в настройки', async ({ page }) => {
      await page.goto('/unsubscribe?token=forged')
      await waitForHydration(page)
      await expect(page.getByText('Ссылка неполная или устарела')).toBeVisible()
      await expect(page.getByRole('link', { name: 'Настроить уведомления' })).toBeVisible()
    })
  })
})
