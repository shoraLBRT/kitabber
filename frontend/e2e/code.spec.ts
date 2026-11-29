import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Код» block (E05-15, ADR-0145) in both profiles against the fake API (e2e/fake-api.mjs): the author picks the
// language and pastes code; the published post shows it exactly as typed (indentation, spaces, tabs), a long line
// scrolls inside the block and never the page, the highlighter loads only when the block comes on screen, and
// «Копировать» puts the code on the clipboard. That the server keeps the code as plain text is CodeBlockTests'.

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

const longLine = `const line = '${'очень длинная строка '.repeat(20)}'`
const code = `def greet(name):\n    if name:\n\t\treturn  "Привет, " + name   \n\n    return None\n${longLine}`

test.describe('блок «Код»', () => {
  test('сохраняет отступы и пробелы, длинная строка прокручивается внутри блока', async ({
    page,
    context,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Пример кода')
    await page.keyboard.press('Enter')
    await press(page.locator('.ce-toolbar__plus'))
    await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Код$/ }))
    const block = page.getByTestId('code-block')
    await expect(block).toHaveCount(1)
    await block.getByTestId('code-language-select').selectOption('python')
    await block.getByTestId('code-input').fill(code)
    await expect(block.getByTestId('code-input')).toHaveValue(code)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const shown = page.getByTestId('post').getByTestId('post-block-code')
    await expect(shown).toHaveAttribute('data-language', 'python')
    await expect(shown.getByTestId('code-language')).toHaveText('Python')
    // Indentation, runs of spaces, tabs and the blank line are what the author typed, before and after highlighting.
    await expect(shown).toHaveAttribute('data-highlight', 'done')
    expect(await shown.getByTestId('code-text').textContent()).toBe(code)
    await expect(shown.locator('.hljs-keyword').first()).toHaveText('def')

    // The long line scrolls inside the block; the page itself never scrolls sideways.
    const pre = shown.locator('pre')
    const sizes = await pre.evaluate((element) => ({
      scroll: element.scrollWidth,
      client: element.clientWidth,
      page: document.documentElement.scrollWidth,
      viewport: document.documentElement.clientWidth,
      tab: getComputedStyle(element).tabSize,
      space: getComputedStyle(element).whiteSpace,
    }))
    expect(sizes.scroll).toBeGreaterThan(sizes.client)
    expect(sizes.page).toBeLessThanOrEqual(sizes.viewport)
    expect(sizes.tab).toBe('4')
    expect(sizes.space).toBe('pre')

    await context.grantPermissions(['clipboard-read', 'clipboard-write'])
    await press(shown.getByTestId('code-copy'))
    await expect(shown.getByTestId('code-copy-status')).toHaveText('Скопировано')
    // Windows gives the clipboard's line ends back as CR LF.
    const copied = await page.evaluate(() => navigator.clipboard.readText())
    expect(copied.replace(/\r\n/g, '\n')).toBe(code)
  })

  test('подсветка подгружается, только когда блок на экране', async ({ page }) => {
    await page.goto('/u/anna/0195f3a0-0000-7000-8000-0000000000cb')
    await waitForHydration(page)
    const shown = page.getByTestId('post-block-code')
    await expect(shown).toHaveAttribute('data-highlight', 'pending')
    await expect(shown.locator('.hljs-keyword')).toHaveCount(0)

    await shown.scrollIntoViewIfNeeded()
    await expect(shown).toHaveAttribute('data-highlight', 'done')
    await expect(shown.locator('.hljs-keyword').first()).toHaveText('function')
    expect(await shown.getByTestId('code-text').textContent()).toBe(
      'function add(a, b) {\n\treturn a + b // сумма\n}',
    )
  })
})
