import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The attachments of a comment (E09-10, FR-COMMENT, ADR-0139) in both profiles against the fake API (e2e/fake-api.mjs,
// which checks them as the server does and answers the comment without keeping it): a picture picked in the form is
// uploaded at once, a comment of it alone goes out and shows it in the tree, and the picture opens in the full-screen
// viewer; a video is attached the same way and drawn as the player. The form's limits and states are in
// tests/comments/CommentAttachments.spec.ts; the server's checks in CommentAttachmentApiTests.

const api = 'http://127.0.0.1:3102'
const short = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'

// Each test its own client address: the fake keeps the latest video of an address (tests run in parallel).
async function signIn(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const address = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address, 'x-e2e-client': randomUUID() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  return address
}

async function picture(page: Page) {
  const base64 = await page.evaluate(() => {
    const canvas = document.createElement('canvas')
    canvas.width = 40
    canvas.height = 30
    const context = canvas.getContext('2d')!
    context.fillStyle = '#3a6'
    context.fillRect(0, 0, 40, 30)
    return canvas.toDataURL('image/jpeg').split(',')[1]!
  })
  return { name: 'photo.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(base64, 'base64') }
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

async function openForm(page: Page) {
  await page.goto(short)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  // No comments yet: the form is open at once.
  await expect(comments.getByRole('textbox', { name: 'Текст комментария' })).toBeVisible()
  return comments
}

test.describe('вложения комментария', () => {
  test('фото без текста уходит в комментарий и открывается в просмотрщике', async ({ page }) => {
    await signIn(page)
    const comments = await openForm(page)
    const send = comments.getByTestId('comment-form-send')
    await expect(send).toBeDisabled()

    await comments.getByTestId('comment-form-photo-input').setInputFiles(await picture(page))
    const attachment = comments.getByTestId('comment-form-attachment')
    await expect(attachment).toHaveAttribute('data-state', 'ready')
    await expect(attachment).toContainText('Фото 1')
    await expectNoHorizontalScroll(page)

    await press(send)
    await expect(comments.getByTestId('comment-form-attachment')).toHaveCount(0)
    const shown = comments.getByTestId('comment-attachment-open')
    await expect(shown).toHaveCount(1)
    // Kept by the server: the picture's sources are the delivery links, not the picked file.
    await expect(comments.getByTestId('comment-attachment-image')).toHaveAttribute('srcset', /__images\//)

    await press(shown)
    const viewer = page.getByRole('dialog', { name: 'Просмотр фото' })
    await expect(viewer).toBeVisible()
    await press(viewer.getByRole('button', { name: 'Закрыть просмотр' }))
    await expect(viewer).toHaveCount(0)
  })

  test('видео прикрепляется и показывается плеером', async ({ page, request }) => {
    const address = await signIn(page)
    const comments = await openForm(page)

    await comments.getByTestId('comment-form-video-input').setInputFiles(clip)
    await expect(comments.getByTestId('comment-form-attachment')).toHaveAttribute('data-state', 'ready')
    await expect(comments.getByTestId('comment-form-photo')).toBeDisabled()
    // The processing ends before the comment is read, so the poster is there.
    const ready = await request.post(`${api}/__video-progress`, {
      headers: { 'x-forwarded-for': address },
      data: { status: 'ready', progress: 100, silent: true },
    })
    expect(ready.ok()).toBe(true)

    await comments.getByRole('textbox', { name: 'Текст комментария' }).fill('Смотрите')
    await press(comments.getByTestId('comment-form-send'))
    const player = comments.getByTestId('comment-attachment-video')
    await expect(player).toBeVisible()
    await expect(player.getByTestId('post-video-poster')).toBeVisible()
    await expect(player.getByRole('button', { name: 'Смотреть' })).toBeVisible()
  })
})
