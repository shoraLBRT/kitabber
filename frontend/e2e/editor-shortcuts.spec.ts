import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Markdown shortcuts and hotkeys of the editor (E05-25, ADR-0161) in both profiles: markers typed at the start of a text
// block become blocks, marked text becomes bold or italic, Ctrl+Z right after a shortcut brings the typed text back,
// the block hotkeys convert the block, and «Горячие клавиши» opens from «?» and by Ctrl+/. On the phone the keys are
// typed through page.keyboard, as a soft keyboard types them. That the combinations are not the browser's is
// tests/editor/shortcuts.spec.ts.

const editor = (page: Page) => page.getByTestId('block-editor')
const blocks = (page: Page) => page.locator('.codex-editor .ce-block')

async function open(page: Page) {
  await page.goto('/write')
  await waitForHydration(page)
  await expect(editor(page)).toHaveAttribute('data-state', 'ready')
  await press(page.locator('.ce-paragraph').first())
}

async function atStep(page: Page, step: number) {
  await expect(editor(page)).toHaveAttribute('data-step', String(step))
}

/** The command key of the page's platform: ⌘ where the page sees an Apple system (the phone's iPhone), else Ctrl. */
async function command(page: Page): Promise<'Meta' | 'Control'> {
  const mac = await page.evaluate(() =>
    /mac|iphone|ipad|ipod/i.test(navigator.platform || navigator.userAgent),
  )
  return mac ? 'Meta' : 'Control'
}

test('turns the markers typed at the start of a text block into blocks', async ({ page }) => {
  await open(page)

  // A marker after other text stays text.
  await page.keyboard.type('Текст - ## не блок')
  await expect(page.locator('.ce-paragraph').first()).toHaveText('Текст - ## не блок')
  await page.keyboard.press('Enter')

  await page.keyboard.type('## Заголовок')
  await expect(page.locator('.ce-block h2')).toHaveText('Заголовок')
  await page.keyboard.press('Enter')
  await page.keyboard.type('### Подзаголовок')
  await expect(page.locator('.ce-block h3')).toHaveText('Подзаголовок')
  await page.keyboard.press('Enter')

  await page.keyboard.type('- пункт')
  const bulleted = page.locator('.cdx-list--unordered')
  await expect(bulleted.locator('li')).toHaveText(['пункт'])
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')

  await page.keyboard.type('1. первый')
  await expect(page.locator('.cdx-list--ordered li')).toHaveText(['первый'])
  await page.keyboard.press('Enter')
  await page.keyboard.press('Enter')

  await page.keyboard.type('> цитата')
  await expect(page.locator('.cdx-quote__text')).toHaveText('цитата')
})

test('turns --- and ``` on Enter into a delimiter and a code block', async ({ page }) => {
  await open(page)

  await page.keyboard.type('---')
  await page.keyboard.press('Enter')
  await expect(page.locator('.ce-delimiter')).toHaveCount(1)
  await page.keyboard.type('после линии')
  await expect(page.locator('.ce-paragraph')).toHaveText(['после линии'])

  await page.keyboard.press('Enter')
  await page.keyboard.type('```python')
  await page.keyboard.press('Enter')
  const code = page.getByTestId('code-block')
  await expect(code).toHaveCount(1)
  await expect(code.getByTestId('code-language-select')).toHaveValue('python')
  await expect(code.getByTestId('code-input')).toBeFocused()
  await page.keyboard.type('print(1)')
  await expect(code.getByTestId('code-input')).toHaveValue('print(1)')
})

test('makes **text** bold and *text* italic as they are typed and types on unmarked', async ({ page }) => {
  await open(page)

  await page.keyboard.type('Это **важно** и *тонко* или _так_ конец')
  const paragraph = page.locator('.ce-paragraph').first()
  await expect(paragraph.locator('b')).toHaveText('важно')
  await expect(paragraph.locator('i')).toHaveText(['тонко', 'так'])
  await expect(paragraph).toHaveText(/^Это\sважно\sи\sтонко\sили\sтак\sконец$/)
  // snake_case stays as it is.
  await page.keyboard.type(' snake_case_name')
  await expect(paragraph).toContainText('snake_case_name')
})

test('brings the typed marker back on undo right after the shortcut', async ({ page }) => {
  await open(page)

  await page.keyboard.type('## ')
  await expect(page.locator('.ce-block h2')).toHaveCount(1)
  await atStep(page, 2)
  if (isTouch()) await press(page.getByTestId('editor-undo'))
  else await page.keyboard.press('ControlOrMeta+z')
  await atStep(page, 1)
  await expect(page.locator('.ce-block h2')).toHaveCount(0)
  await expect(page.locator('.ce-paragraph').first()).toHaveText(/^##\s$/)

  if (isTouch()) await press(page.getByTestId('editor-redo'))
  else await page.keyboard.press('ControlOrMeta+Shift+z')
  await atStep(page, 2)
  await expect(page.locator('.ce-block h2')).toHaveCount(1)
})

test('converts the block with the block hotkeys and keeps its text', async ({ page }) => {
  await open(page)
  const key = await command(page)

  await page.keyboard.type('Строка')
  await page.keyboard.press(`${key}+Alt+Digit2`)
  await expect(page.locator('.ce-block h2')).toHaveText('Строка')
  await page.keyboard.press(`${key}+Alt+Digit3`)
  await expect(page.locator('.ce-block h3')).toHaveText('Строка')
  await page.keyboard.press(`${key}+Shift+Digit8`)
  await expect(page.locator('.cdx-list--unordered li')).toHaveText(['Строка'])
  await page.keyboard.press(`${key}+Shift+Digit7`)
  await expect(page.locator('.cdx-list--ordered li')).toHaveText(['Строка'])
  await page.keyboard.press(`${key}+Alt+Digit0`)
  await expect(page.locator('.ce-paragraph')).toHaveText(['Строка'])
  await expect(blocks(page)).toHaveCount(1)

  // The caret stays in the block: typing goes on there.
  await page.keyboard.type(' дальше')
  await expect(page.locator('.ce-paragraph')).toHaveText(['Строка дальше'])
})

test('lists the hotkeys in «Горячие клавиши» from «?» and by Ctrl+/', async ({ page }) => {
  await open(page)
  const key = await command(page)

  await press(page.getByTestId('editor-shortcuts-open'))
  const help = page.getByRole('dialog', { name: 'Горячие клавиши' })
  await expect(help).toBeVisible()
  await expect(help.getByTestId('shortcuts-markdown')).toContainText('##')
  const heading = help.getByTestId('shortcuts-blocks').getByTestId('shortcut-combo').nth(1)
  await expect(heading.getByTestId('shortcut-words')).toHaveText(
    key === 'Meta' ? 'Cmd+Option+2' : 'Ctrl+Alt+2',
  )
  await page.keyboard.press('Escape')
  await expect(help).toBeHidden()
  // The editor window stays open under it.
  await expect(editor(page)).toBeVisible()

  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.press(`${key}+Slash`)
  await expect(help).toBeVisible()
  await expect(help.getByTestId('shortcuts-editing')).toContainText(key === 'Meta' ? '⌘' : 'Ctrl')
})
