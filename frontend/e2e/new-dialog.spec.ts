import { randomUUID } from 'node:crypto'
import type { Locator, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// «Написать сообщение» in another person's blog (#610, FR-PROFILE, ADR-0219) in both profiles against the fake API, which
// keeps the dialogs per client address and has none with the owner of /u/boris until a message is kept.
const api = 'http://127.0.0.1:3102'
const boris = '0195f3a0-0000-7000-8000-000000000002'

interface Client {
  address: string
  id: string
}

async function newClient(page: Page): Promise<Client> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = { address: `10.${octet()}.${octet()}.${octet()}`, id: randomUUID() }
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client.address, 'x-e2e-client': client.id })
  return client
}

async function signIn(page: Page): Promise<Client> {
  const client = await newClient(page)
  await page.goto('/auth/sign-in?returnTo=/u/boris')
  await page.waitForURL((url) => url.pathname === '/u/boris')
  await waitForHydration(page)
  return client
}

const isDialog = (url: URL) => /^\/messages\/[0-9a-f-]{36}$/u.test(url.pathname)

async function write(page: Page): Promise<Locator> {
  await press(page.getByTestId('blog-message'))
  await page.waitForURL((url) => url.pathname === '/messages/with/boris')
  const screen = page.getByTestId('dialog-screen')
  await expect(screen.getByTestId('dialog-peer')).toHaveText('Борис')
  await expect(screen.getByTestId('dialog-empty')).toBeVisible()
  return screen
}

/** Whether the account has a dialog with the owner of /u/boris. */
async function hasDialog(page: Page): Promise<boolean> {
  return page.evaluate(async () => (await (await fetch('/bff/dialogs/with/boris')).json()).dialog !== null)
}

test.use({ actionTimeout: 10_000 })

test.describe('первое сообщение из блога', () => {
  test('сообщение создаёт диалог, он есть в списке, а кнопка потом открывает его', async ({ page }) => {
    await signIn(page)
    await expectNoHorizontalScroll(page)
    const screen = await write(page)
    await expect(screen.getByTestId('dialog-text')).toBeFocused()
    await expectNoHorizontalScroll(page)

    await screen.getByTestId('dialog-text').fill('Здравствуйте, Борис!')
    await press(screen.getByTestId('dialog-send'))
    await page.waitForURL(isDialog)
    const address = new URL(page.url()).pathname
    await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Здравствуйте, Борис!'])
    await expect(screen.getByTestId('dialog-message')).toHaveAttribute('data-state', 'sent')
    // The screen is the same one: the person goes on writing.
    await expect(screen.getByTestId('dialog-text')).toBeFocused()
    await screen.getByTestId('dialog-text').fill('Как дела?')
    await press(screen.getByTestId('dialog-send'))
    await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Здравствуйте, Борис!', 'Как дела?'])
    await expect(screen.getByTestId('dialog-message').last()).toHaveAttribute('data-state', 'sent')

    // The browser's «Назад» skips the address of the empty dialog.
    await page.goBack()
    await page.waitForURL((url) => url.pathname === '/u/boris')
    await press(page.getByTestId('blog-message'))
    await page.waitForURL((url) => url.pathname === address)
    await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Здравствуйте, Борис!', 'Как дела?'])

    await press(screen.getByTestId('dialog-back'))
    await page.waitForURL((url) => url.pathname === '/messages')
    const row = page.getByTestId('dialog-link').first()
    await expect(row).toContainText('Вы: Как дела?')
    await expect(row).toHaveAttribute('href', address)
    // Another dialog opens as itself.
    await press(page.getByTestId('dialog-link').nth(1))
    await page.waitForURL((url) => isDialog(url) && url.pathname !== address)
    await expect(screen.getByTestId('dialog-message-text')).toHaveCount(1)
  })

  test('гость входит и возвращается к начатому; брошенный диалог ничего не создаёт', async ({ page }) => {
    await newClient(page)
    await page.goto('/u/boris')
    await waitForHydration(page)
    await press(page.getByTestId('blog-message'))
    await page.waitForURL((url) => url.pathname === '/messages/with/boris')
    await waitForHydration(page)
    const screen = page.getByTestId('dialog-screen')
    await expect(screen.getByTestId('dialog-peer')).toHaveText('Борис')
    await screen.getByTestId('dialog-text').fill('Передумаю')

    await press(screen.getByTestId('dialog-back'))
    await page.waitForURL((url) => url.pathname === '/u/boris')
    expect(await hasDialog(page)).toBe(false)
  })

  test('на своём блоге и на странице темы кнопки нет', async ({ page }) => {
    await signIn(page)
    await expect(page.getByTestId('blog-message')).toBeVisible()
    await page.goto('/u/anna')
    await expect(page.getByTestId('blog-registered')).toBeVisible()
    await expect(page.getByTestId('blog-message')).toHaveCount(0)
    await page.goto('/books')
    await expect(page.getByTestId('subscription')).toBeVisible()
    await expect(page.getByTestId('blog-message')).toHaveCount(0)
  })

  test('если собеседник написал первым, открыт его диалог, а набранное остаётся', async ({
    page,
    request,
  }) => {
    const client = await signIn(page)
    const screen = await write(page)
    await screen.getByTestId('dialog-text').fill('Набираю')
    // An event sent before the channel's handshake is lost (#578).
    await expect
      .poll(async () => {
        const state = await (await request.get(`${api}/__realtime?client=${client.id}`)).json()
        return (state.connections as { open: boolean; handshake: boolean }[]).some(
          (c) => c.open && c.handshake,
        )
      })
      .toBe(true)
    await request.post(`${api}/__dialog-arrival`, {
      headers: { 'x-forwarded-for': client.address },
      data: { from: boris, text: 'Я первый' },
    })
    await page.waitForURL(isDialog)
    await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Я первый'])
    await expect(screen.getByTestId('dialog-text')).toHaveValue('Набираю')
  })

  test.describe('отказ и обрыв сети', () => {
    // A refused send reaches the browser as 403 and a lost answer as 502, which the browser logs.
    test.use({ missingResources: ['/messages'] })

    test('отказ объяснён, текст не потерян, диалог не создан', async ({ page, request }) => {
      const client = await signIn(page)
      const refuse = (code: string) =>
        request.post(`${api}/__dialog-refusal`, {
          headers: { 'x-forwarded-for': client.address },
          data: { code },
        })
      const screen = await write(page)
      await refuse('messages.new_dialogs_limit')
      await screen.getByTestId('dialog-text').fill('Привет')
      await press(screen.getByTestId('dialog-send'))
      await expect(screen.getByTestId('dialog-refused')).toHaveText(
        'Вы начали много новых диалогов за сутки. Попробуйте позже.',
      )
      await expect(screen.getByTestId('dialog-text')).toHaveValue('Привет')

      await refuse('messages.recipient_blocked')
      await press(screen.getByTestId('dialog-send'))
      await expect(screen.getByTestId('dialog-refused')).toHaveText(
        'Пользователь ограничил вам отправку сообщений.',
      )
      await expect(screen.getByTestId('dialog-message')).toHaveAttribute('data-state', 'refused')
      await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Привет'])
      expect(new URL(page.url()).pathname).toBe('/messages/with/boris')
      expect(await hasDialog(page)).toBe(false)
    })

    test('первое сообщение с потерянным ответом сохраняется один раз', async ({ page, request }) => {
      const client = await signIn(page)
      const screen = await write(page)
      await request.post(`${api}/__dialog-lose-answers`, {
        headers: { 'x-forwarded-for': client.address },
        data: { count: 1 },
      })
      await screen.getByTestId('dialog-text').fill('Дошло?')
      await press(screen.getByTestId('dialog-send'))
      await page.waitForURL(isDialog)
      await page.reload()
      await waitForHydration(page)
      await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Дошло?'])
    })
  })
})
