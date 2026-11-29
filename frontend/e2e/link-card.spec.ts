import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Ссылка-карточка» block (E05-13, ADR-0144) in both profiles against the fake API (e2e/fake-api.mjs): the server
// makes the card of a link and «copies» its picture, which the editor and the post page show from the site's own image
// links; a link whose host has no preview stays a plain address. On the published post the card is one link out with
// `rel="noopener noreferrer nofollow ugc"`. That the server reads the page itself, ignores what the client sent and
// copies the picture as the author's upload is LinkCardApiTests' and PostLinkCardApiTests'.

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

const blocks = (page: Page) => page.getByTestId('link-card-block')

/** Adds a «Ссылка-карточка» block from the block menu and gives it `link`. */
async function addLinkCard(page: Page, link: string) {
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Ссылка-карточка$/ }))
  const block = blocks(page).last()
  await block.getByTestId('link-card-input').fill(link)
  await press(block.getByTestId('link-card-submit'))
  return block
}

test.describe('блок «Ссылка-карточка»', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  })

  test('сервер делает карточку с картинкой, недоступная ссылка остаётся адресом', async ({ page }) => {
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст до карточки')
    await page.keyboard.press('Enter')

    const card = await addLinkCard(page, 'https://news.example.org/story')
    await expect(card).toHaveAttribute('data-state', 'card')
    await expect(card.getByTestId('link-card-preview')).toContainText('Страница news.example.org')
    await expect(card.getByTestId('link-card-preview')).toContainText('Описание страницы news.example.org')
    await expect(card.getByTestId('link-card-image')).toHaveAttribute(
      'src',
      /\/__images\/[0-9a-f-]{36}-640\.webp$/,
    )

    const plain = await addLinkCard(page, 'https://down.invalid/page')
    await expect(plain).toHaveAttribute('data-state', 'plain')
    await expect(plain.getByRole('status')).toHaveText(
      'Сайт не отдал карточку: ссылка будет показана простым адресом.',
    )

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const shown = post.getByTestId('post-block-link')
    await expect(shown).toHaveCount(2)
    const link = shown.first()
    await expect(link).toHaveAttribute('href', 'https://news.example.org/story')
    await expect(link).toHaveAttribute('target', '_blank')
    await expect(link).toHaveAttribute('rel', 'noopener noreferrer nofollow ugc')
    await expect(link).toContainText('Сайт news.example.org')
    // The picture comes from the site's own image links, never from the page's host.
    await expect(link.locator('img')).toHaveAttribute('srcset', /\/__images\/[0-9a-f-]{36}-320\.webp/)
    await expect(post.getByTestId('link-card-plain')).toHaveText('https://down.invalid/page')
    await expect(post.getByTestId('link-card-plain')).toHaveAttribute(
      'rel',
      'noopener noreferrer nofollow ugc',
    )
  })

  test('не ссылка — ошибка в блоке, которую исправляют в том же поле', async ({ page }) => {
    await press(page.locator('.ce-paragraph').first())
    const block = await addLinkCard(page, 'просто текст')
    await expect(block).toHaveAttribute('data-state', 'error')
    await expect(block.getByRole('alert')).toHaveText(
      'Это не ссылка: нужен адрес, который начинается с https://',
    )

    await block.getByTestId('link-card-input').fill('https://example.com/fixed')
    await press(block.getByTestId('link-card-submit'))
    await expect(block).toHaveAttribute('data-state', 'card')
  })
})
