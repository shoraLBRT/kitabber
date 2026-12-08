import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Who may write (E13-08, FR-MSG, ADR-0204) in both profiles against the fake API (e2e/fake-api.mjs, which keeps the
// setting per client address): «Личные сообщения» in «Приватность и блокировки» saves everyone, the subscriptions or no
// one; a message the recipient does not let in is not retried and the dialog says why. That the server refuses a
// blocked sender and holds to the recipient's setting is tested by the backend (MessagePrivacyApiTests).
const api = 'http://127.0.0.1:3102'

async function signIn(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
  return client
}

test.use({ actionTimeout: 10_000 })

test.describe('кто может писать', () => {
  test('выбор «Никто» в настройках сохраняется', async ({ page }) => {
    await signIn(page)
    await page.goto('/settings/privacy')
    await waitForHydration(page)

    const section = page.getByTestId('message-privacy')
    await expect(section.getByRole('heading', { name: 'Личные сообщения' })).toBeVisible()
    await expect(section.getByRole('radio', { name: 'Все' })).toBeChecked()
    await expectNoHorizontalScroll(page)

    await press(section.getByRole('radio', { name: 'Никто' }))
    await expect(page.getByText('Изменения сохранены')).toBeVisible()

    await page.reload()
    await waitForHydration(page)
    await expect(page.getByTestId('message-privacy').getByRole('radio', { name: 'Никто' })).toBeChecked()
    await expect(page.getByTestId('message-privacy').getByRole('radio', { name: 'Все' })).not.toBeChecked()
  })

  test.describe('отказ получателя', () => {
    // The refused send reaches the browser as 403, which the browser logs.
    test.use({ missingResources: ['/messages'] })

    test('сообщение заблокировавшему не отправляется повторно, диалог объясняет почему', async ({
      page,
      request,
    }) => {
      const client = await signIn(page)
      await request.post(`${api}/__dialog-refusal`, {
        headers: { 'x-forwarded-for': client },
        data: { code: 'messages.recipient_blocked' },
      })
      await page.goto('/messages')
      await waitForHydration(page)
      await press(page.getByTestId('dialog-list').getByTestId('dialog-link').filter({ hasText: 'Борис' }))
      await page.waitForURL((url) => /^\/messages\/[0-9a-f-]{36}$/u.test(url.pathname))
      const screen = page.getByTestId('dialog-screen')
      await expect(screen.getByTestId('dialog-peer')).toHaveText('Борис')

      await screen.getByTestId('dialog-text').fill('Привет')
      await press(screen.getByTestId('dialog-send'))

      const refused = screen.getByTestId('dialog-message').filter({ hasText: 'Привет' })
      await expect(refused).toHaveAttribute('data-state', 'refused')
      await expect(refused).toContainText('Не отправлено.')
      await expect(refused.getByTestId('dialog-resend')).toHaveCount(0)
      await expect(screen.getByTestId('dialog-refused')).toHaveText(
        'Пользователь ограничил вам отправку сообщений.',
      )
      await expectNoHorizontalScroll(page)
    })

    // E13-09, ADR-0218; what counts as a mailing is tested by the backend (MessageAntispamApiTests).
    test('текст, отклонённый антиспамом, возвращается в поле с объяснением', async ({ page, request }) => {
      const client = await signIn(page)
      await request.post(`${api}/__dialog-refusal`, {
        headers: { 'x-forwarded-for': client },
        data: { code: 'messages.repeated_text' },
      })
      await page.goto('/messages')
      await waitForHydration(page)
      await press(page.getByTestId('dialog-list').getByTestId('dialog-link').filter({ hasText: 'Борис' }))
      const screen = page.getByTestId('dialog-screen')
      await expect(screen.getByTestId('dialog-peer')).toHaveText('Борис')

      await screen.getByTestId('dialog-text').fill('Один и тот же текст')
      await press(screen.getByTestId('dialog-send'))

      await expect(screen.getByTestId('dialog-refused')).toHaveText(
        'Вы уже отправили этот текст нескольким людям. Измените его или напишите позже.',
      )
      await expect(screen.getByTestId('dialog-text')).toHaveValue('Один и тот же текст')
      await expect(
        screen.getByTestId('dialog-message').filter({ hasText: 'Один и тот же текст' }),
      ).toHaveCount(0)
      await expectNoHorizontalScroll(page)
    })
  })
})
