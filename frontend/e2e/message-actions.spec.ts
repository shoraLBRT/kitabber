import { randomUUID } from 'node:crypto'
import type { APIRequestContext, Locator, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Changing, deleting and copying a message (E13-05, FR-MSG, ADR-0216) in both profiles against the fake API: the tabs of one
// client address get `messages.edited` and `messages.deleted` as the two people do, and Борис acts through
// /__dialog-peer-action. Who may, until when, and that nothing of a deleted message is kept are the backend's and are tested
// there (MessageActionApiTests). The menu is a dropdown on a desktop and a bottom sheet on a phone, opened by «…» or a long press.
const api = 'http://127.0.0.1:3102'
const boris = '/messages/0195f3a0-0000-7000-8000-00000000d001'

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
}

// An event sent before the channel's handshake is lost (#578), so the test waits for the open connections.
async function connected(request: APIRequestContext, client: Client, count = 1): Promise<void> {
  await expect
    .poll(async () => {
      const state = await (await request.get(`${api}/__realtime?client=${client.id}`)).json()
      return (state.connections as { open: boolean; handshake: boolean }[]).filter(
        (c) => c.open && c.handshake,
      ).length
    })
    .toBe(count)
}

// Through the menu, without a reload: the tab keeps its one realtime connection.
async function openList(page: Page): Promise<void> {
  await waitForHydration(page)
  await press(page.getByTestId(isTouch() ? 'tab-bar' : 'shell-nav').locator('[data-nav="messages"]'))
  await page.waitForURL((url) => url.pathname === '/messages')
}

async function openDialog(page: Page, path = boris): Promise<Locator> {
  await page.goto(path)
  await waitForHydration(page)
  const screen = page.getByTestId('dialog-screen')
  await expect(screen.getByTestId('dialog-message').first()).toBeVisible()
  return screen
}

async function write(screen: Locator, text: string): Promise<Locator> {
  await screen.getByTestId('dialog-text').fill(text)
  await press(screen.getByTestId('dialog-send'))
  const message = screen.getByTestId('dialog-message').filter({ hasText: text })
  await expect(message).toHaveAttribute('data-state', 'sent')
  return message
}

const menuButton = (message: Locator) => message.getByRole('button', { name: /^Действия с сообщением от/u })

function menuItem(page: Page, name: string): Locator {
  return isTouch()
    ? page.getByRole('dialog', { name: 'Действия с сообщением' }).getByRole('button', { name })
    : page.getByRole('menuitem', { name })
}

async function choose(page: Page, message: Locator, name: string): Promise<void> {
  await press(menuButton(message))
  await press(menuItem(page, name))
}

async function peerAction(request: APIRequestContext, client: Client, text?: string): Promise<void> {
  await request.post(`${api}/__dialog-peer-action`, {
    headers: { 'x-forwarded-for': client.address },
    data: { text },
  })
}

test.use({ actionTimeout: 10_000 })

test.describe('действия с сообщением', () => {
  test('правка и удаление видны на другой открытой странице и после перезагрузки', async ({
    page,
    context,
    request,
  }) => {
    const client = newClient()
    await signIn(page, client)
    await openList(page)
    await press(page.getByTestId('dialog-link').filter({ hasText: 'Борис' }))
    const screen = page.getByTestId('dialog-screen')
    await expect(screen.getByTestId('dialog-message')).toHaveCount(1)
    const other = await context.newPage()
    await other.setExtraHTTPHeaders({ 'x-forwarded-for': client.address, 'x-e2e-client': client.id })
    const otherScreen = await openDialog(other)
    await connected(request, client, 2)

    await write(screen, 'Встреча в пять')
    const texts = screen.getByTestId('dialog-message-text')
    const otherTexts = otherScreen.getByTestId('dialog-message-text')
    await expect(otherTexts).toHaveText(['Как дела?', 'Встреча в пять'])

    const own = screen.getByTestId('dialog-message').last()
    await choose(page, own, 'Редактировать')
    const field = screen.getByTestId('message-edit-text')
    await expect(field).toBeFocused()
    await field.fill('Встреча в шесть')
    await expectNoHorizontalScroll(page)
    await press(screen.getByTestId('message-edit-save'))
    for (const shown of [texts, otherTexts]) await expect(shown).toHaveText(['Как дела?', 'Встреча в шесть'])
    await expect(otherScreen.getByTestId('dialog-message-edited')).toHaveText('· изменено')
    await expect(menuButton(own)).toBeFocused()

    await choose(page, own, 'Удалить')
    const question = page.getByRole('dialog', { name: 'Удалить сообщение?' })
    await press(question.getByRole('button', { name: 'Отмена' }))
    await expect(texts).toHaveCount(2)
    await choose(page, own, 'Удалить')
    await press(question.getByRole('button', { name: 'Удалить' }))
    await expect(page.getByText('Сообщение удалено')).toBeVisible()
    for (const shown of [texts, otherTexts]) await expect(shown).toHaveText(['Как дела?'])
    await expect(menuButton(screen.getByTestId('dialog-message').first())).toBeFocused()

    await page.reload()
    await expect(texts).toHaveText(['Как дела?'])
  })

  test('правка и удаление собеседника приходят в диалог и в открытый список', async ({ page, request }) => {
    const client = newClient()
    await signIn(page, client)
    await openList(page)
    const row = page.getByTestId('dialog').filter({ hasText: 'Борис' })
    await expect(row.getByTestId('dialog-preview')).toHaveText('Как дела?')
    await connected(request, client)
    await peerAction(request, client, 'Как жизнь?')
    await expect(row.getByTestId('dialog-preview')).toHaveText('Как жизнь?')

    await press(row.getByTestId('dialog-link'))
    const texts = page.getByTestId('dialog-message-text')
    await expect(texts).toHaveText(['Как жизнь?'])
    await peerAction(request, client, 'Как дела, говорю?')
    await expect(texts).toHaveText(['Как дела, говорю?'])
    await peerAction(request, client)
    await expect(page.getByTestId('dialog-empty')).toBeVisible()

    await press(page.getByTestId('dialog-back'))
    await expect(row.getByTestId('dialog-preview')).toHaveText('Сообщений нет')
  })

  test('текст собеседника копируется, его сообщение не правят и не удаляют', async ({ page, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write'])
    await signIn(page, newClient())
    const screen = await openDialog(page)
    const message = screen.getByTestId('dialog-message').first()
    if (isTouch()) {
      const box = (await message.boundingBox())!
      const at = { clientX: box.x + 12, clientY: box.y + 12, isPrimary: true, pointerType: 'touch' }
      await message.dispatchEvent('pointerdown', at)
      await expect(menuItem(page, 'Скопировать текст')).toBeVisible()
      await message.dispatchEvent('pointerup', at)
    } else await press(menuButton(message))
    await expect(menuItem(page, 'Редактировать')).toHaveCount(0)
    await expect(menuItem(page, 'Удалить')).toHaveCount(0)
    await press(menuItem(page, 'Скопировать текст'))
    await expect(page.getByText('Текст скопирован')).toBeVisible()
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe('Как дела?')
  })

  test('с клавиатуры: меню, правка и отмена; открытые меню, форма и вопрос проходят axe', async ({
    page,
  }) => {
    await signIn(page, newClient())
    const screen = await openDialog(page)
    const message = await write(screen, 'С клавиатуры')
    const button = menuButton(message)
    await button.focus()
    await page.keyboard.press('Enter')
    await expect(menuItem(page, 'Скопировать текст')).toBeFocused()
    expect(await axeProblems(page), 'меню').toEqual([])
    await page.keyboard.press('Escape')
    await expect(button).toBeFocused()

    await page.keyboard.press('Enter')
    await menuItem(page, 'Редактировать').focus()
    await page.keyboard.press('Enter')
    await expect(screen.getByTestId('message-edit-text')).toBeFocused()
    expect(await axeProblems(page), 'форма правки').toEqual([])
    await page.keyboard.press('Escape')
    await expect(button).toBeFocused()

    await page.keyboard.press('Enter')
    await menuItem(page, 'Удалить').focus()
    await page.keyboard.press('Enter')
    const question = page.getByRole('dialog', { name: 'Удалить сообщение?' })
    await expect(question.getByRole('button', { name: 'Отмена' })).toBeFocused()
    expect(await axeProblems(page), 'вопрос').toEqual([])
    await page.keyboard.press('Escape')
    await expect(button).toBeFocused()
  })
})

// The refusal reaches the browser as 403, which it logs.
test.describe('отказ в правке', () => {
  test.use({ missingResources: ['/messages/0195f3a0-0000-7000-8000-00000000d203'] })

  test('причина остаётся под полем вместе с написанным', async ({ page, request }) => {
    const client = newClient()
    await signIn(page, client)
    // Глеб's dialog ends with the person's own message.
    const screen = await openDialog(page, '/messages/0195f3a0-0000-7000-8000-00000000d003')
    const message = screen.getByTestId('dialog-message').last()
    await request.post(`${api}/__dialog-refusal`, {
      headers: { 'x-forwarded-for': client.address },
      data: { code: 'messages.edit_closed' },
    })
    await choose(page, message, 'Редактировать')
    await screen.getByTestId('message-edit-text').fill('После отказа')
    await press(screen.getByTestId('message-edit-save'))
    await expect(screen.getByTestId('message-edit-error')).toHaveText(
      'Время на правку вышло: сообщение можно только удалить.',
    )
    await expect(screen.getByTestId('message-edit-text')).toHaveValue('После отказа')
    await press(screen.getByTestId('message-edit-cancel'))
    await expect(screen.getByTestId('dialog-message-text').last()).toHaveText('До встречи')
  })
})
