import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Опрос» block (E05-16, ADR-0146) in both profiles against the fake API (e2e/fake-api.mjs): the author writes a
// question and options and publishes; a guest sees the options and «Войдите, чтобы проголосовать»; a reader votes, sees
// the counts only then, changes the vote and takes it back. That one account has one vote and that an anonymous poll
// lists no voters is checked on the server (PollApiTests).

const borisPoll = '/u/boris/0195f3a0-0000-7000-8000-0000000000cc'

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

test.describe('блок «Опрос»', () => {
  test('автор добавляет опрос, а после публикации видит его без голосования', async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Вопрос к читателям')
    await page.keyboard.press('Enter')
    await press(page.locator('.ce-toolbar__plus'))
    await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Опрос$/ }))
    const block = page.getByTestId('poll-block')
    await expect(block).toHaveCount(1)
    await block.getByTestId('poll-question').fill('Куда поедем летом?')
    await block.getByTestId('poll-option').nth(0).fill('На море')
    await block.getByTestId('poll-option').nth(1).fill('В горы')
    await press(block.getByTestId('poll-add-option'))
    await expect(block.getByTestId('poll-option')).toHaveCount(3)
    await block.getByTestId('poll-option').nth(2).fill('Останемся дома')
    // By the keyboard: on a phone the block's toolbar lies over the start of the box.
    await block.getByTestId('poll-multiple').focus()
    await page.keyboard.press('Space')
    await expect(block.getByTestId('poll-multiple')).toBeChecked()

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const shown = page.getByTestId('post').getByTestId('post-block-poll')
    await expect(shown.locator('figcaption')).toHaveText('Куда поедем летом?')
    // The author sees the counts without voting, and may still vote.
    await expect(shown).toHaveAttribute('data-state', 'results')
    await expect(shown.getByTestId('poll-percent')).toHaveText(['0%', '0%', '0%'])
    await expect(shown.getByTestId('poll-voters')).toHaveText('Проголосовали: 0')
    await press(shown.getByTestId('poll-start'))
    await expect(shown.locator('input[type="checkbox"]')).toHaveCount(3)
  })

  test('гость видит варианты и предложение войти', async ({ page }) => {
    await page.goto(borisPoll)
    await waitForHydration(page)
    const shown = page.getByTestId('post-block-poll')
    await expect(shown).toHaveAttribute('data-state', 'vote')
    await expect(shown.getByTestId('poll-option')).toHaveText(['Чай', 'Кофе'])
    await expect(shown.getByTestId('poll-results')).toHaveCount(0)
    await press(shown.getByTestId('poll-sign-in'))
    await expect(page.getByTestId('auth-window')).toBeVisible()
  })

  test('читатель голосует, видит результаты, меняет и отменяет голос', async ({ page }) => {
    await signIn(page)
    await page.goto(borisPoll)
    await waitForHydration(page)
    const shown = page.getByTestId('post-block-poll')
    await expect(shown).toHaveAttribute('data-state', 'vote')
    await expect(shown.getByTestId('poll-results')).toHaveCount(0)
    await expect(shown.getByTestId('poll-vote')).toBeDisabled()

    await press(shown.getByTestId('poll-option').filter({ hasText: 'Кофе' }))
    await press(shown.getByTestId('poll-vote'))
    await expect(shown).toHaveAttribute('data-state', 'results')
    await expect(shown.getByTestId('poll-percent')).toHaveText(['0%', '100%'])
    await expect(shown.getByTestId('poll-voters')).toHaveText('Проголосовали: 1')
    await expect(shown.getByTestId('poll-result').nth(1)).toContainText('Ваш выбор')

    await press(shown.getByTestId('poll-change'))
    await press(shown.getByTestId('poll-option').filter({ hasText: 'Чай' }))
    await press(shown.getByTestId('poll-vote'))
    await expect(shown.getByTestId('poll-percent')).toHaveText(['100%', '0%'])
    await expect(shown.getByTestId('poll-voters')).toHaveText('Проголосовали: 1')

    await press(shown.getByTestId('poll-retract'))
    await expect(shown).toHaveAttribute('data-state', 'vote')
    await expect(shown.getByTestId('poll-results')).toHaveCount(0)

    // The page never scrolls sideways at 390 px.
    const sizes = await page.evaluate(() => ({
      page: document.documentElement.scrollWidth,
      viewport: document.documentElement.clientWidth,
    }))
    expect(sizes.page).toBeLessThanOrEqual(sizes.viewport)
  })
})
