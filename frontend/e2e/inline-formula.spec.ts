import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, press, signIn, test, waitForHydration } from './fixtures'

// Formulas in the line of a text (E05-26b, ADR-0151) in both profiles against the fake API (e2e/fake-api.mjs): the
// author selects LaTeX and makes it a formula from the floating panel, sees it drawn in the line and a syntax error in
// its field; undo and copying keep the source; the post shows it in the line, drawn by the site's server, with
// JavaScript off too, and no KaTeX reaches the reader. What the server keeps is InlineFormulaTests'.

async function signInAsClient(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    'x-e2e-client': randomUUID(),
  })
  await signIn(page)
}

async function openEditor(page: Page) {
  await signInAsClient(page)
  await page.goto('/write')
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(page.locator('.ce-paragraph').first())
}

const formulaTool = (page: Page) => page.locator('.ce-inline-toolbar [data-item-name="inlineFormula"]')
const formulas = (page: Page) => page.locator('.ce-paragraph span[data-formula]')

/** Types `source` at the caret, selects it with the keyboard and makes it a formula from the panel. */
async function makeFormula(page: Page, source: string) {
  await page.keyboard.type(source)
  for (let i = 0; i < source.length; i++) await page.keyboard.press('Shift+ArrowLeft')
  await expect(formulaTool(page)).toBeVisible()
  await press(formulaTool(page))
  await expect(page.getByTestId('formula-panel-input')).toBeFocused()
}

const formulaPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000dc'

test.describe('формула в строке', () => {
  test('вводится в строке, ошибка видна автору, пост показывает её в строке', async ({ page }) => {
    await openEditor(page)
    await page.keyboard.type('Энергия ')
    await makeFormula(page, 'E = mc')
    const input = page.getByTestId('formula-panel-input')
    await expect(input).toHaveValue('E = mc')

    await input.fill('E = \\frac{m}{')
    await expect(page.getByTestId('formula-panel-error')).toContainText('Ошибка в формуле')
    await expect(input).toHaveAttribute('aria-invalid', 'true')
    await input.fill('E = mc^2')
    await expect(page.getByTestId('formula-panel-preview').locator('msup')).toHaveCount(1)
    await expect(page.getByTestId('formula-panel-error')).toHaveText('')
    await input.press('Enter')
    await expect(page.getByTestId('formula-panel')).toHaveCount(0)

    // Drawn in the line, and the typing goes on after it.
    await expect(formulas(page)).toHaveAttribute('data-state', 'drawn')
    await expect(formulas(page).locator('math msup')).toHaveCount(1)
    await page.keyboard.type('известна всем')
    await expect(page.locator('.ce-paragraph').first()).toContainText(/известна всем$/)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const line = page.getByTestId('post').locator('p', { hasText: 'Энергия' })
    await expect(line).toContainText('известна всем')
    await expect(line.locator('.formula-inline math msup')).toHaveCount(1)
    await expect(line.locator('annotation')).toHaveText('E = mc^2')
  })

  test('нажатие открывает формулу, отмена и копирование сохраняют исходник', async ({ page }) => {
    await openEditor(page)
    await page.keyboard.type('Пусть ')
    await makeFormula(page, 'x^2')
    await page.getByTestId('formula-panel-done').click()
    await expect(formulas(page)).toHaveAttribute('data-state', 'drawn')

    await press(formulas(page))
    await page.getByTestId('formula-panel-input').fill('y^3')
    await page.getByTestId('formula-panel-input').press('Enter')
    await expect(formulas(page)).toHaveAttribute('data-formula', 'y^3')
    await expect(formulas(page)).toHaveAttribute('data-state', 'drawn')

    await page.keyboard.press('ControlOrMeta+z')
    await expect(formulas(page)).toHaveAttribute('data-formula', 'x^2')
    await expect(formulas(page)).toHaveAttribute('data-state', 'drawn')

    // The browser's own copy and paste: the pasted formula has the source and is drawn.
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.press('Home')
    await page.keyboard.press('Shift+End')
    await page.keyboard.press('ControlOrMeta+c')
    await page.keyboard.press('End')
    await page.keyboard.press('ControlOrMeta+v')
    await expect(formulas(page)).toHaveCount(2)
    await expect(formulas(page).last()).toHaveAttribute('data-formula', 'x^2')
    await expect(formulas(page).last()).toHaveAttribute('data-state', 'drawn')
  })

  test('приходит с сервера готовой, широкая прокручивается в строке, без KaTeX у читателя', async ({
    page,
    browser,
  }) => {
    const answer = await page.request.get(formulaPost)
    expect(answer.ok()).toBe(true)
    const html = await answer.text()
    expect(html).toContain('<msqrt>')
    expect(html).toContain('\\frac{1}{&lt;b&gt;2&lt;/b&gt;</code>')

    const scripts: string[] = []
    page.on('response', (response) => {
      if (response.request().resourceType() === 'script') scripts.push(response.url())
    })
    await page.goto(formulaPost)
    await waitForHydration(page)
    const shown = page.getByTestId('post').locator('.formula-inline')
    await expect(shown).toHaveCount(4)
    await expect(shown.last()).toHaveText('\\frac{1}{<b>2</b>')

    // In the line: the formula's baseline is the text's, so its letters stand on it within a pixel or two.
    const drawn = await shown.first().evaluate((element) => {
      const mark = document.createElement('span')
      mark.style.cssText = 'display:inline-block;width:0;height:0'
      element.after(mark)
      const line = mark.getBoundingClientRect().bottom
      mark.remove()
      const letter = element.querySelector('mi')!.getBoundingClientRect()
      return {
        above: line - letter.top,
        below: letter.bottom - line,
        display: getComputedStyle(element).display,
      }
    })
    expect(drawn.display).toBe('inline-flex')
    expect(drawn.above).toBeGreaterThan(4)
    expect(Math.abs(drawn.below)).toBeLessThan(8)

    // The wide one scrolls in its box; the page does not move sideways.
    const wide = await shown.nth(2).evaluate((element) => ({
      scrolls: element.scrollWidth > element.clientWidth,
      page: document.documentElement.scrollWidth <= document.documentElement.clientWidth,
    }))
    expect(wide).toEqual({ scrolls: true, page: true })

    expect(scripts.length).toBeGreaterThan(0)
    const katex: string[] = []
    for (const url of scripts) {
      if ((await (await page.request.get(url)).text()).includes('KaTeX parse error')) katex.push(url)
    }
    expect(katex).toEqual([])

    const noScript = await browser.newContext({ javaScriptEnabled: false })
    try {
      const reader = await noScript.newPage()
      await reader.goto(new URL(formulaPost, page.url()).toString())
      await expect(reader.locator('.formula-inline math msup')).toHaveCount(1)
    } finally {
      await noScript.close()
    }
  })
})
