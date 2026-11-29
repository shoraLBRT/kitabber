import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Галерея» block (E05-12, ADR-0133) in both profiles against the fake API (e2e/fake-api.mjs, which takes JPEG and
// refuses anything else): several pictures are added in one pick and upload each on its own, a failed one leaves the
// others, they are reordered with the buttons, the grid follows the count, the picker takes at most ten, and the
// published post shows the pictures in the author's order with one caption. The pictures are drawn by the browser's
// canvas, each of its own width, so their order shows in the width of each picture.

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** A picture `width` pixels wide and 30 high in `type`, drawn by the page's canvas. */
async function picture(page: Page, width: number, type: 'image/jpeg' | 'image/png' = 'image/jpeg') {
  const base64 = await page.evaluate(
    ({ width, type }) => {
      const canvas = document.createElement('canvas')
      canvas.width = width
      canvas.height = 30
      const context = canvas.getContext('2d')!
      context.fillStyle = '#3a6'
      context.fillRect(0, 0, width, 30)
      return canvas.toDataURL(type).split(',')[1]!
    },
    { width, type },
  )
  return {
    name: `photo-${width}.${type === 'image/jpeg' ? 'jpg' : 'png'}`,
    mimeType: type,
    buffer: Buffer.from(base64, 'base64'),
  }
}

type Picture = Awaited<ReturnType<typeof picture>>

/** Writes a line of text, adds a «Галерея» block from the block menu and gives the picker that opens `pictures`. */
async function addGallery(page: Page, pictures: Picture[]) {
  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.type('Текст до галереи')
  await page.keyboard.press('Enter')
  const chooser = page.waitForEvent('filechooser')
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Галерея$/ }))
  const picker = await chooser
  expect(picker.isMultiple()).toBe(true)
  await picker.setFiles(pictures)
}

const block = (page: Page) => page.getByTestId('gallery-block')
const items = (page: Page) => block(page).getByTestId('gallery-item')
const widths = (page: Page) =>
  items(page)
    .locator('img')
    .evaluateAll((images) => images.map((image) => (image as HTMLImageElement).naturalWidth))

test.describe('блок «Галерея»', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  })

  test('фото добавляются пачкой, переставляются и публикуются в порядке автора', async ({ page }) => {
    // The uploads wait until the indicators have been seen.
    let release!: () => void
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/media', async (route) => {
      await held
      await route.continue()
    })

    await addGallery(page, [await picture(page, 40), await picture(page, 50), await picture(page, 60)])
    await expect(block(page)).toHaveAttribute('data-state', 'uploading')
    await expect(items(page)).toHaveCount(3)
    await expect(items(page).first().getByRole('progressbar', { name: 'Загружаем фото…' })).toBeVisible()
    release()
    await expect(block(page)).toHaveAttribute('data-state', 'ready')

    // Three pictures: one wide over two.
    await expect(block(page).locator('.ce-gallery__row')).toHaveCount(2)
    await expect(block(page).locator('.ce-gallery__row').first()).toHaveAttribute('data-size', '1')
    await expect.poll(() => widths(page)).toEqual([40, 50, 60])

    await press(items(page).nth(2).getByRole('button', { name: 'Переставить раньше' }))
    await press(items(page).first().getByRole('button', { name: 'Переставить позже' }))
    await expect.poll(() => widths(page)).toEqual([60, 40, 50])

    await press(block(page).locator('.ce-gallery__caption'))
    await page.keyboard.type('Три зелёных прямоугольника')
    await press(page.getByTestId('editor-publish'))

    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const gallery = page.getByTestId('post').getByTestId('post-block-gallery')
    await expect(gallery).toHaveAttribute('data-count', '3')
    await expect(gallery.getByTestId('post-gallery-row')).toHaveCount(2)
    const shown = gallery.getByTestId('post-gallery-picture')
    await expect(shown).toHaveCount(3)
    expect(await shown.evaluateAll((images) => images.map((image) => image.getAttribute('width')))).toEqual([
      '60',
      '40',
      '50',
    ])
    await expect(shown.first()).toHaveAttribute('srcset', /-320\.webp 320w, .*-1920\.webp 1920w$/)
    await expect(gallery.locator('figcaption')).toHaveText('Три зелёных прямоугольника')
  })

  test('неудачное фото не мешает остальным; удалённое не публикуется', async ({ page }) => {
    await addGallery(page, [
      await picture(page, 40),
      await picture(page, 50, 'image/png'),
      await picture(page, 60),
    ])

    await expect(block(page)).toHaveAttribute('data-state', 'error')
    await expect(items(page).nth(1)).toHaveAttribute('data-state', 'error')
    await expect(items(page).nth(1).getByRole('alert')).toHaveText(
      'Такой формат не подходит: нужны JPEG, PNG, GIF или WebP.',
    )
    await expect(items(page).nth(0)).toHaveAttribute('data-state', 'ready')
    await expect(items(page).nth(2)).toHaveAttribute('data-state', 'ready')

    await press(items(page).nth(1).getByRole('button', { name: 'Убрать фото' }))
    await expect(items(page)).toHaveCount(2)
    await expect(block(page)).toHaveAttribute('data-state', 'ready')
    await expect(block(page).locator('.ce-gallery__row')).toHaveCount(1)
    await expect(block(page).locator('.ce-gallery__row')).toHaveAttribute('data-size', '2')

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    await expect(page.getByTestId('post')).toContainText('Текст до галереи')
    await expect(page.getByTestId('post-gallery-picture')).toHaveCount(2)
  })

  test('в галерею входит не больше десяти фото', async ({ page }) => {
    const pictures: Picture[] = []
    for (let i = 0; i < 11; i++) pictures.push(await picture(page, 20 + i))
    await addGallery(page, pictures)

    await expect(items(page)).toHaveCount(10)
    await expect(block(page).getByRole('status')).toHaveText(
      'В галерее не больше 10 фото: лишние не добавлены.',
    )
    await expect(block(page)).toHaveAttribute('data-state', 'ready')
    await expect(block(page).getByTestId('gallery-add')).toHaveCount(0)
    expect(
      await block(page)
        .locator('.ce-gallery__row')
        .evaluateAll((rows) => rows.map((row) => (row as HTMLElement).dataset.size)),
    ).toEqual(['3', '3', '2', '2'])
  })
})
