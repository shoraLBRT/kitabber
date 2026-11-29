import { randomUUID } from 'node:crypto'
import type { Locator, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Персона» and «Число» blocks (E05-19, ADR-0159) in both profiles against the fake API (e2e/fake-api.mjs): the
// author adds a person's card with a photo, a name and a caption, and a big number with its caption, from the block
// menu; the post page shows a figure with the round photo and a paragraph with the value in large type. A long name,
// caption and value wrap inside the content column: the page never scrolls sideways at 390 px. That the server keeps
// the fields within their limits and the photo is the author's own is PersonNumberBlockTests' and PostApiTests'.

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

/** A 40×30 JPEG drawn by the page's canvas. */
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
  return { name: 'anna.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(base64, 'base64') }
}

/** Adds the block `title` from the menu of the «+» of the empty text block with the caret. */
async function addBlock(page: Page, title: string) {
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: new RegExp(`^${title}$`) }))
}

/** The page does not scroll sideways: its content is not wider than the window. */
async function pageFits(page: Page) {
  const width = await page.evaluate(() => ({
    page: document.documentElement.scrollWidth,
    viewport: document.documentElement.clientWidth,
  }))
  expect(width.page).toBeLessThanOrEqual(width.viewport)
}

/** `inner` lies inside `outer` horizontally. */
async function inside(inner: Locator, outer: Locator) {
  const a = (await inner.boundingBox())!
  const b = (await outer.boundingBox())!
  expect(a.x).toBeGreaterThanOrEqual(b.x - 1)
  expect(a.x + a.width).toBeLessThanOrEqual(b.x + b.width + 1)
}

const longPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000d0'

test.describe('блоки «Персона» и «Число»', () => {
  test('автор добавляет персону с фото и число, пост показывает карточку и крупное число', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Кто делает журнал')
    await page.keyboard.press('Enter')

    await addBlock(page, 'Персона')
    const card = page.getByTestId('person-block')
    await expect(card).toHaveCount(1)
    const name = card.getByRole('textbox', { name: 'Имя' })
    await expect(name).toBeFocused()
    await page.keyboard.type('Анна Петрова')
    // Enter goes to the caption.
    await page.keyboard.press('Enter')
    await expect(card.locator('.ce-person__caption')).toBeFocused()
    await page.keyboard.type('Главный редактор')
    await card.getByTestId('person-photo-input').setInputFiles(await picture(page))
    await expect(card).toHaveAttribute('data-state', 'ready')
    await expect(card.getByRole('button', { name: 'Заменить фото' })).toBeVisible()
    await expect(card.getByRole('button', { name: 'Убрать фото' })).toBeVisible()

    // Enter in the caption goes on with a text block after the card.
    await press(card.locator('.ce-person__caption'))
    await page.keyboard.press('End')
    await page.keyboard.press('Enter')
    await expect(page.locator('.ce-paragraph')).toHaveCount(2)
    await addBlock(page, 'Число')
    const number = page.getByTestId('number-block')
    await expect(number.getByRole('textbox', { name: 'Число, например 42 %' })).toBeFocused()
    await page.keyboard.type('42 %')
    await page.keyboard.press('Enter')
    await page.keyboard.type('рост за год')
    await pageFits(page)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const shown = post.getByRole('figure', { name: /Анна Петрова/ })
    await expect(shown).toHaveAttribute('data-testid', 'post-block-person')
    await expect(shown.locator('figcaption')).toHaveText(/Анна Петрова\s*Главный редактор/)
    const photo = shown.getByTestId('person-photo')
    await expect(photo).toHaveAttribute('alt', '')
    await expect(photo).not.toHaveCSS('border-radius', '0px')
    const box = (await photo.boundingBox())!
    expect(Math.round(box.width)).toBe(Math.round(box.height))

    const value = post.getByTestId('post-block-number')
    await expect(value.getByTestId('number-value')).toHaveText('42 %')
    await expect(value).toContainText('рост за год')
    await pageFits(page)
  })

  test('длинные имя, подпись и число переносятся, страница не уходит вбок', async ({ page }) => {
    await page.goto(longPost)
    await waitForHydration(page)
    const post = page.getByTestId('post')
    const card = post.getByTestId('post-block-person')
    await expect(card).toBeVisible()
    // Without a photo the card shows the first letter, hidden from screen readers.
    await expect(card.locator('.person__initial')).toHaveText('К')
    await expect(card.locator('.person__initial')).toHaveAttribute('aria-hidden', 'true')
    await inside(card.getByTestId('person-name'), card)
    await inside(card.locator('.person__caption'), card)

    const numbers = post.getByTestId('post-block-number')
    await expect(numbers).toHaveCount(2)
    await inside(numbers.first().getByTestId('number-value'), post)
    // The value is in large type, on the accent colour of the theme.
    const sizes = await numbers.first().evaluate((element) => ({
      value: parseFloat(getComputedStyle(element.querySelector('strong')!).fontSize),
      caption: parseFloat(getComputedStyle(element.querySelector('.number__caption')!).fontSize),
    }))
    expect(sizes.value).toBeGreaterThan(sizes.caption * 1.5)
    await pageFits(page)

    // The dark theme draws them too.
    await page.emulateMedia({ colorScheme: 'dark' })
    await expect(card).toBeVisible()
    await pageFits(page)
  })
})
