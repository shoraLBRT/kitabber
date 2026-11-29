import { randomUUID } from 'node:crypto'
import type { Locator, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Таблица» block (E05-28, ADR-0153) in both profiles against the fake API (e2e/fake-api.mjs): the author adds a
// table from the block menu, adds and removes rows and columns with the buttons under it and marks the heading row;
// a table pasted from a spreadsheet becomes a table block; on the post page the table is a <table> with <th
// scope="col"> whose wide content scrolls inside the block, by the keyboard too, while the page never scrolls
// sideways. That the server cleans the cells and refuses a ragged or oversized table is TableBlockTests'.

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

async function openEditor(page: Page) {
  await signIn(page)
  await page.goto('/write')
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
}

/** The texts of the cells of the editor's table, row by row. */
async function cells(table: Locator) {
  return table
    .locator('tr')
    .evaluateAll((rows) =>
      rows.map((row) => Array.from(row.querySelectorAll('td'), (cell) => cell.textContent ?? '')),
    )
}

/** The page does not scroll sideways: its content is not wider than the window. */
async function pageFits(page: Page) {
  const width = await page.evaluate(() => ({
    page: document.documentElement.scrollWidth,
    viewport: document.documentElement.clientWidth,
  }))
  expect(width.page).toBeLessThanOrEqual(width.viewport)
}

const tablePost = '/u/anna/0195f3a0-0000-7000-8000-0000000000cf'

test.describe('блок «Таблица»', () => {
  test('строки и столбцы добавляются и удаляются, пост показывает таблицу с заголовком', async ({ page }) => {
    await openEditor(page)
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Население городов')
    await page.keyboard.press('Enter')
    await press(page.locator('.ce-toolbar__plus'))
    await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Таблица$/ }))

    const table = page.getByTestId('table-block')
    await expect(table).toHaveCount(1)
    await expect(table.locator('td')).toHaveCount(4)
    const cell = (row: number, column: number) =>
      table.locator(`td[aria-label="Строка ${row}, столбец ${column}"]`)

    await press(cell(1, 1))
    await page.keyboard.type('Город')
    await press(cell(1, 2))
    await page.keyboard.type('Жители')
    // Enter goes to the cell below.
    await page.keyboard.press('Enter')
    await expect(cell(2, 2)).toBeFocused()
    await page.keyboard.type('1,3 млн')
    await press(cell(2, 1))
    await page.keyboard.type('Казань')

    await press(table.getByRole('button', { name: 'Добавить строку' }))
    await expect(cell(3, 1)).toBeFocused()
    await page.keyboard.type('Самара')
    await press(table.getByRole('button', { name: 'Добавить столбец' }))
    await expect(cell(3, 2)).toBeFocused()
    expect(await cells(table)).toEqual([
      ['Город', '', 'Жители'],
      ['Казань', '', '1,3 млн'],
      ['Самара', '', ''],
    ])

    // The new column is the caret's; then the row of Самара.
    await press(table.getByRole('button', { name: 'Удалить столбец 2' }))
    await press(cell(3, 1))
    await press(table.getByRole('button', { name: 'Удалить строку 3' }))
    expect(await cells(table)).toEqual([
      ['Город', 'Жители'],
      ['Казань', '1,3 млн'],
    ])

    await press(table.getByRole('checkbox', { name: 'Первая строка — заголовок' }))
    await expect(table.getByRole('checkbox', { name: 'Первая строка — заголовок' })).toBeChecked()
    await pageFits(page)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const shown = page.getByTestId('post').getByTestId('post-block-table')
    await expect(shown.locator('thead th[scope="col"]')).toHaveText(['Город', 'Жители'])
    await expect(shown.locator('tbody td')).toHaveText(['Казань', '1,3 млн'])
  })

  test('широкая таблица прокручивается внутри блока, страница — нет', async ({ page }) => {
    await page.goto(tablePost)
    await waitForHydration(page)
    const region = page.getByRole('region', { name: 'Таблица, прокручивается вбок' })
    await expect(region).toBeVisible()
    await expect(region.locator('thead th')).toHaveCount(12)

    const sizes = await region.evaluate((element) => ({
      scroll: element.scrollWidth,
      client: element.clientWidth,
    }))
    expect(sizes.scroll).toBeGreaterThan(sizes.client)
    await pageFits(page)

    // The region takes focus, so the keyboard scrolls it.
    await region.focus()
    await expect(region).toBeFocused()
    await page.keyboard.press('ArrowRight')
    await expect.poll(() => region.evaluate((element) => element.scrollLeft)).toBeGreaterThan(0)
    await pageFits(page)
  })

  test.describe('вставка из таблицы', () => {
    // Google Sheets' cells carry no handlers, but a web page's table may: the Content-Security-Policy refuses the
    // onclick attribute as soon as the clipboard's HTML is parsed (#497), and nothing runs.
    test.use({ allowedViolations: ['script-src-attr'] })

    test('таблица из буфера обмена распознаётся и становится блоком', async ({ page }) => {
      await openEditor(page)
      const paragraph = page.locator('.ce-paragraph').first()
      await press(paragraph)
      await paragraph.evaluate((element) => {
        const html =
          '<meta charset="utf-8"><google-sheets-html-origin><style>td{border:1px solid #ccc}</style>' +
          '<table><thead><tr><th>Город</th><th onclick="alert(1)">Жители</th></tr></thead>' +
          '<tbody><tr><td style="font-weight:bold">Казань</td><td colspan="2">1,3 млн</td></tr></tbody></table>' +
          '</google-sheets-html-origin>'
        const transfer = new DataTransfer()
        transfer.setData('text/html', html)
        transfer.setData('text/plain', 'Город\tЖители\nКазань\t1,3 млн')
        element.dispatchEvent(
          new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }),
        )
      })

      const table = page.getByTestId('table-block')
      await expect(table).toHaveCount(1)
      // The empty text block the paste landed in is taken by the table.
      await expect(page.locator('.ce-paragraph')).toHaveCount(0)
      expect(await cells(table)).toEqual([
        ['Город', 'Жители', ''],
        ['Казань', '1,3 млн', ''],
      ])
      await expect(table.locator('td b')).toHaveText('Казань')
      await expect(table.getByRole('checkbox', { name: 'Первая строка — заголовок' })).toBeChecked()
      await expect(page.locator('.codex-editor [onclick], .codex-editor style')).toHaveCount(0)
    })
  })
})
