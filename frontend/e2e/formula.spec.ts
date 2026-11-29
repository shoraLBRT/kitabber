import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Формула» block (E05-26, ADR-0151) in both profiles against the fake API (e2e/fake-api.mjs): the author types
// LaTeX and sees the formula drawn while typing, and a syntax error under the field; the published post shows the
// formula as MathML the site's server drew — it is in the server's HTML and shows with JavaScript off — and a reader's
// page runs no KaTeX. That the source is kept as plain text is FormulaBlockTests'; the security of the drawing is
// tests/post/formula-security.spec.ts'.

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

const formulaPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000ce'

test.describe('блок «Формула»', () => {
  test('предпросмотр рисуется при вводе, ошибка видна автору, пост показывает формулу', async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Сумма ряда')
    await page.keyboard.press('Enter')
    await press(page.locator('.ce-toolbar__plus'))
    await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Формула$/ }))
    const block = page.getByTestId('formula-block')
    await expect(block).toHaveCount(1)
    const input = block.getByTestId('formula-input')
    const preview = block.getByTestId('formula-preview')
    const error = block.getByTestId('formula-error')
    await expect(preview).toHaveAttribute('data-state', 'empty')

    await input.fill('\\sum_{k=1}^{n} k = \\frac{n(n+1)}{2')
    await expect(error).toBeVisible()
    await expect(error).toContainText('Ошибка в формуле')
    await expect(input).toHaveAttribute('aria-invalid', 'true')

    await input.fill('\\sum_{k=1}^{n} k = \\frac{n(n+1)}{2}')
    await expect(preview).toHaveAttribute('data-state', 'drawn')
    await expect(preview.locator('math mfrac')).toHaveCount(1)
    await expect(error).toBeHidden()

    // A wide formula scrolls inside the preview; the page does not move sideways.
    const width = await page.evaluate(() => ({
      page: document.documentElement.scrollWidth,
      viewport: document.documentElement.clientWidth,
    }))
    expect(width.page).toBeLessThanOrEqual(width.viewport)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const shown = page.getByTestId('post').getByTestId('post-block-formula')
    await expect(shown).toHaveAttribute('data-formula', 'drawn')
    await expect(shown.locator('math[display="block"] mfrac')).toHaveCount(1)
    await expect(shown.locator('annotation')).toHaveText('\\sum_{k=1}^{n} k = \\frac{n(n+1)}{2}')
  })

  test('формула приходит с сервера готовой, без скрипта KaTeX у читателя', async ({ page, browser }) => {
    // The server's HTML, before any script: the formula is already MathML, the broken one is its escaped source.
    const answer = await page.request.get(formulaPost)
    expect(answer.ok()).toBe(true)
    const html = await answer.text()
    expect(html).toContain('<math')
    expect(html).toContain('data-formula="failed"')
    expect(html).toContain('\\frac{1}{&lt;b&gt;2&lt;/b&gt;')

    // No script the reader's page runs is KaTeX.
    const scripts: string[] = []
    page.on('response', (response) => {
      if (response.request().resourceType() === 'script') scripts.push(response.url())
    })
    await page.goto(formulaPost)
    await waitForHydration(page)
    const [drawn, failed] = [
      page.getByTestId('post-block-formula').first(),
      page.getByTestId('post-block-formula').last(),
    ]
    await expect(drawn).toHaveAttribute('data-formula', 'drawn')
    await expect(drawn.locator('math msup')).toHaveCount(1)
    await expect(failed).toHaveAttribute('data-formula', 'failed')
    await expect(failed).toContainText('Формулу не удалось показать')
    await expect(failed.getByTestId('formula-source')).toHaveText('\\frac{1}{<b>2</b>')
    await expect(failed.locator('b')).toHaveCount(0)
    expect(scripts.length).toBeGreaterThan(0)
    const katex: string[] = []
    for (const url of scripts) {
      if ((await (await page.request.get(url)).text()).includes('KaTeX parse error')) katex.push(url)
    }
    expect(katex).toEqual([])

    // With JavaScript off the formula is there all the same.
    const noScript = await browser.newContext({ javaScriptEnabled: false })
    try {
      const reader = await noScript.newPage()
      await reader.goto(new URL(formulaPost, page.url()).toString())
      await expect(reader.getByTestId('post-block-formula').first().locator('math msup')).toHaveCount(1)
    } finally {
      await noScript.close()
    }
  })
})
