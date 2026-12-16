import type { Page } from '@playwright/test'
import { expect, press, test, waitForHydration } from './fixtures'

// Keys pressed right after one another in the block editor (#349, #597): nothing here waits between them, so a new block
// must listen to the keys from the moment it has the caret (patches/, ADR-0273).

const paragraphs = (page: Page) => page.locator('.ce-paragraph')

async function open(page: Page) {
  await page.goto('/write')
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(paragraphs(page).first())
}

test('Enter right after typing always starts a new block with the caret in it', async ({ page }) => {
  await open(page)
  const lines = ['Первый', 'Второй', 'Третий', 'Четвёртый', 'Пятый', 'Шестой']
  for (const line of lines) {
    await page.keyboard.type(line)
    await page.keyboard.press('Enter')
  }
  await expect(paragraphs(page)).toHaveText([...lines, ''])
  await expect(paragraphs(page).last()).toBeFocused()
})

test('«/» right after Enter opens the block menu', async ({ page }) => {
  await open(page)
  await page.keyboard.type('Первый')
  await page.keyboard.press('Enter')
  await page.keyboard.press('/')
  const menu = page.locator('.ce-toolbox .ce-popover--opened > .ce-popover__container')
  await expect(menu).toBeVisible()
  // It stays open after Editor.js reports the change and the history records it.
  await expect(page.getByTestId('block-editor')).not.toHaveAttribute('data-step', '0')
  await expect(menu).toBeVisible()
})
