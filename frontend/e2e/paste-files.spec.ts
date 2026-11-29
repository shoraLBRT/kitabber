import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Pasting and dropping files into the editor (E05-11, ADR-0142) in both profiles against the fake API (e2e/fake-api.mjs,
// which takes JPEG pictures and MP4 videos). The browser's clipboard and drag are not used: the page builds a
// DataTransfer with the files and gives it to the paste or drop event, as the browser does for a real one (on a phone a
// picture pasted from the gallery app comes the same way).

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

interface Transfer {
  name: string
  type: string
  /** The file's bytes in base64; a picture is drawn by the page's canvas when left out. */
  base64?: string
}

const jpeg = (name: string): Transfer => ({ name, type: 'image/jpeg' })
// The start of an MP4: the media service tells a video by its `ftyp` box.
const mp4: Transfer = {
  name: 'clip.mp4',
  type: 'video/mp4',
  base64: Buffer.concat([
    Buffer.from([0x00, 0x00, 0x00, 0x20]),
    Buffer.from('ftypisom', 'latin1'),
    Buffer.alloc(240),
  ]).toString('base64'),
}
const pdf: Transfer = {
  name: 'report.pdf',
  type: 'application/pdf',
  base64: Buffer.from('%PDF-1.4').toString('base64'),
}

/**
 * Dispatches a `paste` on the first text block, or a `drop` at the top or the bottom of block `at`, with `files`
 * (dragover first, as the browser does).
 */
async function transfer(
  page: Page,
  kind: 'paste' | 'drop',
  files: Transfer[],
  at = 0,
  edge: 'top' | 'bottom' = 'top',
) {
  await page.evaluate(
    ({ kind, files, at, edge }) => {
      const data = new DataTransfer()
      for (const file of files) {
        let bytes: Uint8Array<ArrayBuffer>
        if (file.base64) bytes = Uint8Array.from(atob(file.base64), (char) => char.charCodeAt(0))
        else {
          const canvas = document.createElement('canvas')
          canvas.width = 40
          canvas.height = 30
          canvas.getContext('2d')!.fillRect(0, 0, 40, 30)
          bytes = Uint8Array.from(atob(canvas.toDataURL('image/jpeg').split(',')[1]!), (char) =>
            char.charCodeAt(0),
          )
        }
        data.items.add(new File([bytes], file.name, { type: file.type }))
      }
      const blocks = document.querySelectorAll<HTMLElement>('[data-testid="block-editor-holder"] .ce-block')
      if (kind === 'paste') {
        const target = document.querySelector<HTMLElement>('.ce-paragraph')!
        target.dispatchEvent(
          new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }),
        )
        return
      }
      const block = blocks[at]!
      const box = block.getBoundingClientRect()
      const init = {
        dataTransfer: data,
        clientX: box.left + 10,
        clientY: edge === 'top' ? box.top + 2 : box.bottom - 2,
        bubbles: true,
        cancelable: true,
      }
      block.dispatchEvent(new DragEvent('dragover', init))
      block.dispatchEvent(new DragEvent('drop', init))
    },
    { kind, files, at, edge },
  )
}

const holder = (page: Page) => page.getByTestId('block-editor-holder')
const kinds = (page: Page) =>
  holder(page)
    .locator('.ce-block')
    .evaluateAll((blocks) =>
      blocks.map(
        (block) => block.querySelector<HTMLElement>('[data-testid$="-block"]')?.dataset.testid ?? 'text',
      ),
    )

test.describe('вставка и перенос файлов в редактор', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст поста')
  })

  test('вставленная картинка загружается и становится блоком «Фото»', async ({ page }) => {
    await transfer(page, 'paste', [jpeg('pasted.jpg')])
    const block = page.getByTestId('image-block')
    await expect(block).toHaveAttribute('data-state', 'ready')
    await expect(block.locator('img')).toHaveJSProperty('naturalWidth', 40)
    expect(await kinds(page)).toEqual(['text', 'image-block'])
    await expect(page.locator('.ce-paragraph').first()).toHaveText('Текст поста')
  })

  test('несколько картинок становятся галереей, больше десяти — первые десять и сообщение', async ({
    page,
  }) => {
    const many = Array.from({ length: 11 }, (_, at) => jpeg(`photo-${at + 1}.jpg`))
    await transfer(page, 'paste', many)
    const gallery = page.getByTestId('gallery-block')
    await expect(gallery).toHaveAttribute('data-state', 'ready')
    await expect(gallery.getByTestId('gallery-item')).toHaveCount(10)
    await expect(gallery).toContainText('В галерее не больше 10 фото: лишние не добавлены.')
    expect(await kinds(page)).toEqual(['text', 'gallery-block'])
  })

  test('неподходящий файл даёт понятную ошибку, и ничего не вставлено', async ({ page }) => {
    await transfer(page, 'paste', [pdf])
    await expect(page.getByTestId('toasts-assertive')).toContainText(
      'Такой файл нельзя вставить: report.pdf. Подходят фото JPEG, PNG, GIF, WebP и видео MP4, MOV, WebM.',
    )
    expect(await kinds(page)).toEqual(['text'])
  })

  test('перенос показывает место и вставляет файлы между блоками, картинки и видео — по порядку', async ({
    page,
  }) => {
    // A drop at the top of the text block lands before it.
    await transfer(page, 'drop', [jpeg('first.jpg')], 0, 'top')
    await expect(page.getByTestId('image-block')).toHaveAttribute('data-state', 'ready')
    expect(await kinds(page)).toEqual(['image-block', 'text'])

    // The highlight: the editor is the drop zone while files are over it, the line shows where they land.
    await page.evaluate(() => {
      const data = new DataTransfer()
      data.items.add(new File(['x'], 'a.jpg', { type: 'image/jpeg' }))
      const block = document.querySelectorAll<HTMLElement>('.ce-block')[1]!
      const box = block.getBoundingClientRect()
      block.dispatchEvent(
        new DragEvent('dragover', {
          dataTransfer: data,
          clientY: box.bottom - 2,
          bubbles: true,
          cancelable: true,
        }),
      )
    })
    await expect(holder(page)).toHaveAttribute('data-file-drop', 'true')
    await expect(holder(page).locator('.ce-block').nth(1)).toHaveAttribute('data-drop', 'after')

    // Two pictures and a video at the bottom of the text: a gallery, then a video block.
    await transfer(page, 'drop', [jpeg('a.jpg'), jpeg('b.jpg'), mp4], 1, 'bottom')
    await expect(holder(page)).not.toHaveAttribute('data-file-drop', 'true')
    await expect(holder(page).locator('[data-drop]')).toHaveCount(0)
    await expect(page.getByTestId('gallery-block')).toHaveAttribute('data-state', 'ready')
    await expect(page.getByTestId('video-block')).toHaveAttribute('data-state', /^(uploading|processing)$/)
    expect(await kinds(page)).toEqual(['image-block', 'text', 'gallery-block', 'video-block'])
  })
})
