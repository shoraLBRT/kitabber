import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Mentions and hashtags with the suggestion (E05-21, ADR-0148) in both profiles against the fake API
// (e2e/fake-api.mjs): `@` and the start of a name open the list of blogs once typing pauses, `#` the list of tags; the
// keyboard picks a blog, a tap a tag. The published post shows the mention as a link to the blog with its name as it
// is now (the server keeps the id alone, PostMentionApiTests), the tag as a link to its feed. That the mentioned person
// is notified is NotificationGenerationTests'.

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

test.describe('упоминания и хэштеги с подсказкой', () => {
  test('@ подсказывает блоги, # — теги; в посте упоминание ведёт в блог, тег — в ленту тега', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Привет, @Бор')
    const list = page.getByTestId('editor-suggestions')
    await expect(list).toHaveAttribute('data-state', 'found')
    const blog = list.getByRole('option', { name: /@Борис/ })
    await expect(blog).toHaveAttribute('aria-selected', 'true')
    // The list stays on the screen, on a phone as wide as the screen less its margins.
    const box = (await list.boundingBox())!
    const width = page.viewportSize()!.width
    expect(box.x).toBeGreaterThanOrEqual(0)
    expect(box.x + box.width).toBeLessThanOrEqual(width)
    await page.keyboard.press('Enter')
    await expect(list).toHaveCount(0)
    const mention = page.locator('.ce-paragraph a[data-mention]')
    await expect(mention).toHaveText('@Борис')

    await page.keyboard.type('смотрим #ки')
    await expect(list).toHaveAttribute('data-state', 'found')
    await expect(list.getByRole('option')).toHaveCount(2)
    await press(list.getByRole('option', { name: /#кинотеатр/ }))
    await expect(list).toHaveCount(0)
    await expect(page.locator('.ce-paragraph').first()).toContainText('#кинотеатр')

    // Esc closes the list and the text stays as it was typed.
    await page.keyboard.type('и @Ан')
    await expect(list).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(list).toHaveCount(0)
    await expect(page.locator('.ce-paragraph').first()).toContainText('и @Ан')

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const shown = post.locator('a.mention')
    await expect(shown).toHaveText('@Борис')
    await expect(shown).toHaveAttribute('href', '/u/boris')
    await expect(post.getByRole('link', { name: '#кинотеатр' })).toHaveAttribute(
      'href',
      `/tags/${encodeURIComponent('кинотеатр')}`,
    )

    await press(shown)
    await page.waitForURL((url) => url.pathname === '/u/boris')
  })

  test('подсказка говорит, когда ничего не нашлось и когда она не загрузилась', async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('@Никтотакой')
    const list = page.getByTestId('editor-suggestions')
    await expect(list).toHaveAttribute('data-state', 'empty')
    await expect(list).toHaveText('Ничего не нашлось')
    await page.keyboard.type(' #сбой')
    await expect(list).toHaveAttribute('data-state', 'error')
    await expect(list).toHaveText('Не удалось загрузить подсказки')
  })
})
