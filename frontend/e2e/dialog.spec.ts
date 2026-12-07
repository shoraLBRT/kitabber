import { randomUUID } from 'node:crypto'
import type { APIRequestContext, Locator, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The dialog screen (E13-03, FR-MSG, ADR-0203) in both profiles against the fake API (e2e/fake-api.mjs), which keeps
// three dialogs per client address — Борис with two unread messages first — and tells the tabs of the address
// `messages.sent` and `dialogs.read`, as the API does to the account's topic. A message from Борис comes without a
// reload; a send whose answer is lost is sent again with the same key and kept once; the own message is «доставлено», then
// «прочитано» when Борис opens the dialog (E13-06, ADR-0217). Who gets the events and the
// keeping by key are the backend's and are tested there (MessageDeliveryApiTests).
const api = 'http://127.0.0.1:3102'

interface Client {
  address: string
  id: string
}

function newClient(): Client {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { address: `10.${octet()}.${octet()}.${octet()}`, id: randomUUID() }
}

async function signIn(page: Page, client: Client): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client.address, 'x-e2e-client': client.id })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

// An event sent before the channel's handshake is lost (#578), so the test waits for the tab's connection.
async function connected(request: APIRequestContext, client: Client): Promise<void> {
  await expect
    .poll(async () => {
      const state = await (await request.get(`${api}/__realtime?client=${client.id}`)).json()
      return (state.connections as { open: boolean; handshake: boolean }[]).filter(
        (c) => c.open && c.handshake,
      ).length
    })
    .toBe(1)
}

function badge(page: Page): Locator {
  return isTouch()
    ? page.getByTestId('tab-bar').locator('[data-nav="messages"]').getByTestId('tab-badge')
    : page.getByTestId('shell-nav').locator('[data-nav="messages"]').getByTestId('nav-badge')
}

// Through the menu, without a reload: the tab keeps its one realtime connection.
async function openBoris(page: Page): Promise<Locator> {
  const item = isTouch()
    ? page.getByTestId('tab-bar').locator('[data-nav="messages"]')
    : page.getByTestId('shell-nav').locator('[data-nav="messages"]')
  await press(item)
  await page.waitForURL((url) => url.pathname === '/messages')
  await press(page.getByTestId('dialog-list').getByTestId('dialog-link').filter({ hasText: 'Борис' }))
  await page.waitForURL((url) => /^\/messages\/[0-9a-f-]{36}$/u.test(url.pathname))
  const screen = page.getByTestId('dialog-screen')
  await expect(screen.getByTestId('dialog-peer')).toHaveText('Борис')
  return screen
}

test.use({ actionTimeout: 10_000 })

test.describe('диалог', () => {
  test('сообщение собеседника приходит без перезагрузки, открытый диалог прочитан', async ({
    page,
    request,
  }) => {
    const client = newClient()
    await signIn(page, client)
    await expect(badge(page)).toHaveText('3')

    const screen = await openBoris(page)
    await expect(screen.getByTestId('dialog-message-text')).toHaveText(['Как дела?'])
    // Opening the dialog read Борис's two messages: Вера's one is left. A phone's dialog takes the whole screen without
    // the bottom bar (E13-10, ADR-0205), so there the counter is read on the list at the end.
    if (!isTouch()) await expect(badge(page)).toHaveText('1')
    await connected(request, client)

    await request.post(`${api}/__dialog-arrival`, {
      headers: { 'x-forwarded-for': client.address },
      data: { text: 'Ты тут?' },
    })

    const messages = screen.getByTestId('dialog-message')
    await expect(messages.getByTestId('dialog-message-text')).toHaveText(['Как дела?', 'Ты тут?'])
    await expect(messages.last()).toHaveAttribute('data-own', 'false')
    await expectNoHorizontalScroll(page)
    // The screen marks the new message read at once: the counter stays at Вера's one.
    if (isTouch()) {
      await press(screen.getByTestId('dialog-back'))
      await page.waitForURL((url) => url.pathname === '/messages')
    }
    await expect(badge(page)).toHaveText('1')
  })

  test('своё сообщение доставлено, а прочитано — когда собеседник открыл диалог', async ({
    page,
    request,
  }) => {
    const client = newClient()
    await signIn(page, client)
    const screen = await openBoris(page)
    await connected(request, client)
    const status = (root: Locator) =>
      root.getByTestId('dialog-message').filter({ hasText: 'Прочти' }).getByTestId('dialog-message-status')

    await screen.getByTestId('dialog-text').fill('Прочти')
    await press(screen.getByTestId('dialog-send'))
    await expect(status(screen)).toHaveText('· доставлено')
    // The other person's message has no mark.
    await expect(screen.getByTestId('dialog-message-status')).toHaveCount(1)

    await request.post(`${api}/__dialog-peer-read`, { headers: { 'x-forwarded-for': client.address } })
    await expect(status(screen)).toHaveText('· прочитано')
    await expectNoHorizontalScroll(page)
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme })
      expect(await axeProblems(page), colorScheme).toEqual([])
    }

    await page.reload()
    await waitForHydration(page)
    await expect(status(page.getByTestId('dialog-screen'))).toHaveText('· прочитано')
  })

  test.describe('обрыв сети', () => {
    // The lost answer reaches the browser as 502 from the site's server, which the browser logs.
    test.use({ missingResources: ['/messages'] })

    test('при обрыве сети сообщение отправляется повторно и не дублируется', async ({ page, request }) => {
      const client = newClient()
      await signIn(page, client)
      const screen = await openBoris(page)
      await connected(request, client)
      // The next send reaches the API, but its answer is lost: the page sends it again with the same key.
      await request.post(`${api}/__dialog-lose-answers`, {
        headers: { 'x-forwarded-for': client.address },
        data: { count: 1 },
      })

      await screen.getByTestId('dialog-text').fill('Дошло?')
      await press(screen.getByTestId('dialog-send'))

      const sent = screen.getByTestId('dialog-message').filter({ hasText: 'Дошло?' })
      await expect(sent).toHaveCount(1)
      await expect(sent).toHaveAttribute('data-state', 'sent', { timeout: 15_000 })
      await expect(sent).toHaveAttribute('data-own', 'true')
      await expect(screen.getByTestId('dialog-text')).toHaveValue('')

      await page.reload()
      await waitForHydration(page)
      await expect(page.getByTestId('dialog-screen').getByTestId('dialog-message-text')).toHaveText([
        'Как дела?',
        'Дошло?',
      ])
    })
  })
})
