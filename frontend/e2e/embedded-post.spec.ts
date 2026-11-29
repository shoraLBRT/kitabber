import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The «Встроенный пост» block (E05-20, ADR-0160) in both profiles against the fake API (e2e/fake-api.mjs): the author
// pastes the address of a post of this site into an empty paragraph, which becomes the post's card; the published post
// shows the card as a link to that post. A deleted embedded post is a placeholder. That the block keeps the id alone,
// and that the server applies the reader's rules to the card, is EmbeddedPostBlockTests' and EmbeddedPostApiTests'.

const embedded = '0195f3a0-0000-7000-8000-0000000000d0'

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

test.describe('блок «Встроенный пост»', () => {
  test('ссылка на пост платформы в пустом абзаце становится карточкой, пост показывает её ссылкой', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Читайте также')
    await page.keyboard.press('Enter')
    await expect(page.locator('.ce-paragraph')).toHaveCount(2)

    const address = new URL(`/u/anna/${embedded}-persony`, page.url()).href
    await page
      .locator('.ce-paragraph')
      .nth(1)
      .evaluate((element, text) => {
        const transfer = new DataTransfer()
        transfer.setData('text/plain', text)
        element.dispatchEvent(
          new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }),
        )
      }, address)

    const block = page.getByTestId('embedded-post-block')
    await expect(block).toHaveAttribute('data-state', 'shown')
    await expect(block.getByTestId('embedded-post-title')).toHaveText('Персоны и числа')
    await expectNoHorizontalScroll(page)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const card = page.getByTestId('post').getByTestId('post-block-embedded-post')
    await expect(card.getByTestId('embedded-post-title')).toHaveText('Персоны и числа')
    await expect(card.getByTestId('embedded-post-author')).toHaveText('Анна')
    await expect(card).toHaveAttribute('href', `/u/anna/${embedded}`)
    await expectNoHorizontalScroll(page)

    await press(card)
    await page.waitForURL((url) => url.pathname === `/u/anna/${embedded}`)
    await expect(page.getByTestId('post')).toContainText('Персоны и числа')
  })

  test('удалённый пост показывается заглушкой без ссылки', async ({ page }) => {
    await page.goto('/u/anna/0195f3a0-0000-7000-8000-0000000000d1')
    await waitForHydration(page)
    const post = page.getByTestId('post')
    await expect(post.getByTestId('post-block-embedded-post')).toHaveCount(1)
    const placeholder = post.getByTestId('post-block-embedded-post-placeholder')
    await expect(placeholder).toHaveText('Пост удалён')
    await expect(placeholder).toHaveAttribute('role', 'note')
    await expect(placeholder.locator('a')).toHaveCount(0)
    await expectNoHorizontalScroll(page)
  })
})
