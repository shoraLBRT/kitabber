import type { Locator, Page } from '@playwright/test'
import { axeProblems, tabTo } from './accessibility'
import { expect, expectNoHorizontalScroll, press, signOut, test, waitForHydration } from './fixtures'

// Pictures in private messages (E13-04, FR-MSG, ADR-0215) in both profiles against the fake API (e2e/fake-api.mjs), which
// keeps the dialogs and their pictures per client address: a picture is sent and opens in the viewer; its address gives
// nothing to a guest and to another person. Who the participants are, and that no other way leads to a picture, is the
// backend's and is tested there (MessageImageApiTests).
const api = 'http://127.0.0.1:3102'
const dialog = '/messages/0195f3a0-0000-7000-8000-00000000d001'

function newAddress(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page, address = newAddress()): Promise<string> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
  return address
}

async function openDialog(page: Page): Promise<Locator> {
  await page.goto(dialog)
  await waitForHydration(page)
  const screen = page.getByTestId('dialog-screen')
  await expect(screen.getByTestId('dialog-message').first()).toBeVisible()
  return screen
}

async function png(page: Page, width = 400, height = 300): Promise<string> {
  return page.evaluate(
    ([w, h]) => {
      const canvas = document.createElement('canvas')
      canvas.width = w!
      canvas.height = h!
      const context = canvas.getContext('2d')!
      context.fillStyle = '#3a6'
      context.fillRect(0, 0, w!, h!)
      return canvas.toDataURL('image/png').split(',')[1]!
    },
    [width, height],
  )
}

const file = (base64: string) => ({
  name: 'photo.png',
  mimeType: 'image/png',
  buffer: Buffer.from(base64, 'base64'),
})

test.use({ actionTimeout: 10_000 })

test('фото без текста отправляется и открывается в просмотрщике', async ({ page }) => {
  await signIn(page)
  const screen = await openDialog(page)
  const send = screen.getByTestId('dialog-send')
  await expect(send).toBeDisabled()

  await screen.getByTestId('dialog-attach-input').setInputFiles([file(await png(page))])
  await expect(screen.getByTestId('dialog-attachment')).toHaveAttribute('data-state', 'ready')
  await expectNoHorizontalScroll(page)
  await press(send)

  const message = screen.getByTestId('dialog-message').last()
  await expect(message).toHaveAttribute('data-state', 'sent')
  await expect(screen.getByTestId('dialog-attachment')).toHaveCount(0)
  const picture = message.getByTestId('message-image')
  await expect(picture).toHaveAttribute('src', /^\/bff\/dialogs\/[0-9a-f-]{36}\/images\/[0-9a-f-]{36}$/)
  await expect(picture).toHaveAttribute('data-state', 'loaded')
  const box = (await picture.boundingBox())!
  expect(box.width / box.height).toBeCloseTo(4 / 3, 1)
  await expectNoHorizontalScroll(page)

  await press(message.getByTestId('message-image-open'))
  const viewer = page.getByRole('dialog', { name: 'Просмотр фото' })
  await expect(viewer.locator('img')).toHaveAttribute('data-state', 'loaded')
  await page.keyboard.press('Escape')
  await expect(viewer).toHaveCount(0)

  // After a reload the picture is read from the server, and the row of the list names it.
  await page.reload()
  await expect(page.getByTestId('message-image')).toHaveAttribute('data-state', 'loaded')
  await press(page.getByTestId('dialog-back'))
  const row = page.getByTestId('dialog-link').filter({ hasText: 'Борис' })
  await expect(row.getByTestId('dialog-preview')).toHaveText('Вы: Фото')
})

test('по ссылке на вложение посторонний ничего не получает', async ({ page, browser, request, baseURL }) => {
  const headers = { 'x-forwarded-for': await signIn(page) }
  const screen = await openDialog(page)
  await screen.getByTestId('dialog-attach-input').setInputFiles([file(await png(page))])
  await press(screen.getByTestId('dialog-send'))
  const picture = screen.getByTestId('message-image')
  await expect(picture).toHaveAttribute('data-state', 'loaded')
  await expect(picture).toHaveAttribute('src', /^\/bff\//)
  const link = baseURL! + (await picture.getAttribute('src'))!

  // Its owner reads it; only their browser may keep the answer, and it asks again each time.
  const own = await page.request.get(link, { headers })
  expect(own.status()).toBe(200)
  expect(own.headers()['cache-control']).toBe('private, no-cache')
  const again = await page.request.get(link, {
    headers: { ...headers, 'if-none-match': own.headers().etag! },
  })
  expect(again.status()).toBe(304)

  // The same link without a session.
  const guest = await request.get(link, { headers: { ...headers, 'if-none-match': own.headers().etag! } })
  expect(guest.status()).toBe(401)
  expect(guest.headers()['content-type']).not.toContain('image')
  expect(guest.headers()['cache-control']).not.toContain('public')

  // The same link with another person's session.
  const context = await browser.newContext({ baseURL })
  const other = await context.newPage()
  const stranger = await other.request.get(link, { headers: { 'x-forwarded-for': await signIn(other) } })
  expect(stranger.status()).toBe(404)
  expect(stranger.headers()['content-type']).not.toContain('image')
  await context.close()

  // The owner's browser that kept the picture and signed out: the kept copy is asked about, not shown. A real sign-out,
  // not cleared cookies: an answer to a background request of the page may set the session cookie again (#606). Only
  // the sign-out ends the session on the server, so the old cookie put back opens nothing either.
  const kept = await browser.newContext({ baseURL })
  await kept.addCookies([{ name: 'cookie_consent', value: 'v1.analytics-0', url: baseURL! }])
  const tab = await kept.newPage()
  await signIn(tab, headers['x-forwarded-for'])
  const read = () => tab.evaluate(async (url) => (await fetch(url)).status, link)
  const sessionCookie = async () => (await kept.cookies()).find((cookie) => cookie.name === 'auth.session')
  expect(await read()).toBe(200)
  const old = (await sessionCookie())!
  await signOut(tab)
  expect(await read()).toBe(401)
  await kept.addCookies([old])
  expect(await read()).toBe(401)
  expect((await sessionCookie())?.value).toBe(old.value)
  await kept.close()
})

test.describe('отказ', () => {
  test('фото собеседника видно в диалоге, недоступное и не принятое объяснены', async ({ page, request }) => {
    const address = await signIn(page)
    const image = { png: await png(page), width: 400, height: 300 }
    const headers = { 'x-forwarded-for': address }
    await request.post(`${api}/__dialog-arrival`, { headers, data: { image } })
    await request.post(`${api}/__dialog-arrival`, {
      headers,
      data: { image: { ...image, available: false } },
    })

    const screen = await openDialog(page)
    await expect(screen.getByTestId('message-image')).toHaveAttribute('data-state', 'loaded')
    await expect(screen.getByTestId('message-image-missing')).toHaveText('Фото недоступно')

    // A drawing the browser shows but the media service does not take.
    const svg = Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="8" height="8"/>')
    await screen
      .getByTestId('dialog-attach-input')
      .setInputFiles([{ name: 'a.svg', mimeType: 'image/svg+xml', buffer: svg }])
    const draft = screen.getByTestId('dialog-attachment')
    await expect(draft).toHaveAttribute('data-state', 'error')
    await expect(draft.getByRole('alert')).toBeVisible()
    await expect(screen.getByTestId('dialog-send')).toBeDisabled()
    await press(draft.getByRole('button', { name: 'Убрать фото 1' }))
    await expect(draft).toHaveCount(0)
  })
})

test('фото прикрепляется, убирается и открывается с клавиатуры', async ({ page }) => {
  await signIn(page)
  const screen = await openDialog(page)
  const attach = screen.getByRole('button', { name: 'Прикрепить фото' })
  const picture = file(await png(page))
  const pick = async () => {
    const chooser = page.waitForEvent('filechooser')
    await page.keyboard.press('Enter')
    await (await chooser).setFiles([picture])
    await expect(screen.getByTestId('dialog-attachment')).toHaveAttribute('data-state', 'ready')
  }
  await tabTo(page, attach)
  await pick()
  expect(await axeProblems(page), 'axe: the picked photo').toEqual([])
  await tabTo(page, screen.getByRole('button', { name: 'Убрать фото 1' }), 'Shift+Tab')
  await page.keyboard.press('Enter')
  await expect(screen.getByTestId('dialog-attachment')).toHaveCount(0)
  await expect(attach).toBeFocused()
  await pick()
  await tabTo(page, screen.getByTestId('dialog-send'))
  await page.keyboard.press('Enter')
  await expect(screen.getByTestId('dialog-text')).toBeFocused()

  const open = screen.getByRole('button', { name: 'Открыть на весь экран: Фото в сообщении' })
  await expect(screen.getByTestId('message-image')).toHaveAttribute('data-state', 'loaded')
  expect(await axeProblems(page), 'axe: the sent photo').toEqual([])
  await tabTo(page, open, 'Shift+Tab')
  await page.keyboard.press('Enter')
  const viewer = page.getByRole('dialog', { name: 'Просмотр фото' })
  await expect(viewer).toBeVisible()
  expect(await axeProblems(page), 'axe: the viewer').toEqual([])
  await page.keyboard.press('Escape')
  await expect(viewer).toHaveCount(0)
  await expect(open).toBeFocused()
})
