import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Аудио» and «Файл» blocks (E05-18, ADR-0158) in both profiles against the fake API (e2e/fake-api.mjs): the author
// uploads an MP3 and a PDF; the editor and the published post show the browser's player, which loads nothing until
// played, and the file's name, size and type with «Скачать»; the download comes under the file's original name. A file
// the media service refuses names the formats. The checks of type and size and the headers of the real download are
// the backend's (UploadRulesTests, AttachmentApiTests); that a block takes only the author's own file is PostApiTests'.
// The e2e Chromium may lack codecs, so the player's attributes are checked, not its playback.

async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    'x-e2e-client': randomUUID(),
  })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

const voice = {
  name: 'voice.mp3',
  mimeType: 'audio/mpeg',
  buffer: Buffer.concat([
    Buffer.from('ID3', 'latin1'),
    Buffer.from([0x04, 0, 0, 0, 0, 0, 0]),
    Buffer.alloc(300),
  ]),
}

const article = {
  name: 'Статья полностью.pdf',
  mimeType: 'application/pdf',
  buffer: Buffer.concat([Buffer.from('%PDF-1.7\n', 'latin1'), Buffer.alloc(2048 - 9)]),
}

const program = { name: 'setup.exe', mimeType: 'application/octet-stream', buffer: Buffer.from('MZ\x90\x00') }

/** Adds a block named `title` from the block menu and gives the picker that opens `file`. */
async function addBlock(page: Page, title: string, file: typeof voice) {
  const chooser = page.waitForEvent('filechooser')
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: new RegExp(`^${title}$`) }))
  await (await chooser).setFiles(file)
}

test.describe('блоки «Аудио» и «Файл»', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  })

  test('аудио играет встроенный плеер, файл скачивается под своим именем', async ({ page }) => {
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Запись и статья')
    await page.keyboard.press('Enter')
    await addBlock(page, 'Аудио', voice)
    const audio = page.getByTestId('audio-block')
    await expect(audio).toHaveAttribute('data-state', 'ready')
    const editorPlayer = audio.getByTestId('audio-player')
    await expect(editorPlayer).toHaveAttribute('preload', 'none')
    await expect(editorPlayer).toHaveAttribute('src', /\/api\/v1\/media\/[0-9a-f-]{36}\/audio$/)
    await press(audio.locator('.ce-attachment__caption'))
    await page.keyboard.type('Голос автора')

    // «+» stands at an empty text block: a new one after the first line takes the file.
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.press('End')
    await page.keyboard.press('Enter')
    await addBlock(page, 'Файл', article)
    const file = page.getByTestId('file-block')
    await expect(file).toHaveAttribute('data-state', 'ready')
    await expect(file.getByTestId('file-name')).toHaveText('Статья полностью.pdf')
    await expect(file.getByTestId('file-size')).toHaveText('2 КБ')

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const player = post.getByTestId('post-block-audio').locator('audio')
    await expect(player).toHaveAttribute('controls', '')
    await expect(player).toHaveAttribute('preload', 'none')
    await expect(player).toHaveAttribute(
      'src',
      /^http:\/\/127\.0\.0\.1:3102\/api\/v1\/media\/[0-9a-f-]{36}\/audio$/,
    )
    // Nothing is fetched until the reader presses play.
    await expect.poll(() => player.evaluate((element: HTMLAudioElement) => element.networkState)).not.toBe(2)
    await expect(post.getByTestId('post-block-audio').locator('figcaption')).toHaveText('Голос автора')

    const card = post.getByTestId('post-block-file')
    await expect(card.getByTestId('post-file-name')).toHaveText('Статья полностью.pdf')
    await expect(card.getByTestId('post-file-size')).toHaveText('2 КБ')
    await expect(card.locator('.post-blocks__file-type')).toHaveText('PDF')
    const downloading = page.waitForEvent('download')
    await press(card.getByRole('link', { name: 'Скачать файл «Статья полностью.pdf», 2 КБ' }))
    const download = await downloading
    expect(download.suggestedFilename()).toBe('Статья полностью.pdf')
  })

  test('файл не того типа отклонён с перечнем форматов; блок заменяют или удаляют', async ({ page }) => {
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст до файла')
    await page.keyboard.press('Enter')
    await addBlock(page, 'Файл', program)
    const file = page.getByTestId('file-block')
    await expect(file).toHaveAttribute('data-state', 'error')
    await expect(file.getByRole('alert')).toContainText('Такой файл не подходит: нужны PDF')
    await expect(file.getByRole('button', { name: 'Повторить' })).toHaveCount(0)

    const chooser = page.waitForEvent('filechooser')
    await press(file.getByRole('button', { name: 'Заменить' }))
    await (await chooser).setFiles(article)
    await expect(file).toHaveAttribute('data-state', 'ready')

    await addBlock(page, 'Аудио', article)
    const audio = page.getByTestId('audio-block')
    await expect(audio).toHaveAttribute('data-state', 'error')
    await expect(audio.getByRole('alert')).toContainText('нужны MP3')
    await press(audio.getByRole('button', { name: 'Удалить' }))
    await expect(audio).toHaveCount(0)
    await expect(file).toHaveAttribute('data-state', 'ready')
  })
})
