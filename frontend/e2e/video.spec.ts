import { randomUUID } from 'node:crypto'
import type { APIRequestContext, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Видео» block (E06-14, ADR-0136) in both profiles against the fake API (e2e/fake-api.mjs): the author uploads a
// video, sees «Обработка видео: N %» from the account's `media.video` events, and after a break in the realtime
// channel, whose events are lost, the state the server has; a ready video shows its poster in the editor and on the
// published post. A failed processing names its reason and offers «Заменить» and «Удалить». The fake API stands in
// for the workers host (POST /__video-progress); the processing itself and who gets the event are the backend's
// (VideoProcessingTests, VideoApiTests), and that the block takes only the author's own video is PostApiTests'.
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
}

// An event sent before the channel is up is lost, so the test waits for the tab's connection.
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

/** The workers host moves the client's latest video to `state` and tells its tabs, unless `silent`. */
async function processing(request: APIRequestContext, client: Client, state: Record<string, unknown>) {
  const response = await request.post(`${api}/__video-progress`, {
    headers: { 'x-forwarded-for': client.address },
    data: state,
  })
  expect(response.ok()).toBe(true)
}

// The start of an MP4: the media service tells a video by its `ftyp` box.
const clip = {
  name: 'clip.mp4',
  mimeType: 'video/mp4',
  buffer: Buffer.concat([
    Buffer.from([0x00, 0x00, 0x00, 0x20]),
    Buffer.from('ftypisom', 'latin1'),
    Buffer.alloc(240),
  ]),
}

const block = (page: Page) => page.getByTestId('video-block')

/** Writes a line of text, adds a «Видео» block from the block menu and gives the picker that opens the clip. */
async function addVideo(page: Page) {
  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.type('Текст до видео')
  await page.keyboard.press('Enter')
  const chooser = page.waitForEvent('filechooser')
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Видео$/ }))
  await (await chooser).setFiles(clip)
}

test.describe('блок «Видео»', () => {
  let client: Client

  test.beforeEach(async ({ page, request }) => {
    client = newClient()
    await signIn(page, client)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    // The connection of the page before /write may linger in the fake; a drop closes it, and only this page reconnects.
    await request.post(`${api}/__realtime/drop?client=${client.id}`)
    await connected(request, client)
  })

  test('автор видит прогресс обработки, после разрыва связи — состояние сервера, затем постер в посте', async ({
    page,
    request,
  }) => {
    await addVideo(page)
    await expect(block(page)).toHaveAttribute('data-state', 'processing')
    await expect(block(page).getByTestId('video-progress')).toHaveText('Обработка видео: 0 %')

    await processing(request, client, { status: 'processing', progress: 42 })
    await expect(block(page).getByTestId('video-progress')).toHaveText('Обработка видео: 42 %')
    await expect(block(page).getByRole('progressbar', { name: 'Обработка видео' })).toHaveAttribute(
      'value',
      '42',
    )

    // The channel breaks and the video gets ready meanwhile: its event is lost, the reconnect asks the server.
    await request.post(`${api}/__realtime/drop?client=${client.id}`)
    await processing(request, client, { status: 'ready', progress: 100, silent: true })
    await expect(block(page)).toHaveAttribute('data-state', 'ready', { timeout: 15_000 })
    const poster = block(page).getByTestId('video-poster')
    await expect(poster).toBeVisible()
    await expect(poster).toHaveAttribute('src', /\/api\/v1\/media\/[0-9a-f-]{36}\/video\/poster\.jpg$/)

    await press(block(page).locator('.ce-video__caption'))
    await page.keyboard.type('Закат у моря')
    await press(page.getByTestId('editor-publish'))

    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const video = page.getByTestId('post').getByTestId('post-block-video')
    await expect(video.getByRole('button', { name: 'Смотреть' })).toBeVisible()
    await expect(video.getByTestId('post-video-poster')).toHaveAttribute(
      'src',
      /^http:\/\/127\.0\.0\.1:3102\/api\/v1\/media\/[0-9a-f-]{36}\/video\/poster\.jpg$/,
    )
    await expect(video.locator('figcaption')).toHaveText('Закат у моря')
  })

  test('видео, обработанное до ответа на загрузку, показано готовым без перезагрузки', async ({
    page,
    request,
  }) => {
    // The answer to the upload waits until the processing is over: its events come before the page knows the file.
    await page.route('**/bff/video', async (route) => {
      const response = await route.fetch()
      await processing(request, client, { status: 'ready', progress: 100 })
      await route.fulfill({ response })
    })
    await addVideo(page)
    await expect(block(page)).toHaveAttribute('data-state', 'ready')
    await expect(block(page).getByTestId('video-poster')).toBeVisible()
  })

  test('провал обработки показан с причиной; видео заменяют или удаляют', async ({ page, request }) => {
    await addVideo(page)
    await expect(block(page)).toHaveAttribute('data-state', 'processing')

    await processing(request, client, { status: 'failed', failure: 'video_too_long' })
    await expect(block(page)).toHaveAttribute('data-state', 'error')
    await expect(block(page).getByRole('alert')).toHaveText(
      'Видео слишком длинное: можно не больше 10 минут.',
    )

    // «Заменить» takes another file: a new upload with its own processing.
    const chooser = page.waitForEvent('filechooser')
    await press(block(page).getByRole('button', { name: 'Заменить' }))
    await (await chooser).setFiles(clip)
    await expect(block(page)).toHaveAttribute('data-state', 'processing')

    await processing(request, client, { status: 'failed', failure: 'video_processing_failed' })
    await expect(block(page).getByRole('alert')).toHaveText(
      'Не удалось обработать видео. Попробуйте ещё раз или выберите другой файл.',
    )
    await expect(block(page).getByRole('button', { name: 'Повторить' })).toBeVisible()

    await press(block(page).getByRole('button', { name: 'Удалить' }))
    await expect(block(page)).toHaveCount(0)
    await expect(page.locator('.ce-paragraph').first()).toHaveText('Текст до видео')
  })
})
