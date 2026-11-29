import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Эмбед» block (E05-14, ADR-0140) in both profiles against the fake API (e2e/fake-api.mjs): a YouTube link
// becomes an embed, a link off the allow list a card, a bad link an error in the block. On the published post the
// embed is a facade until the reader presses «Загрузить содержимое YouTube»; only then the page has the service's
// sandboxed iframe. The player's host is answered by page.route, so the test never reaches the internet. Which links
// the server embeds (RuTube, VK Видео, Telegram, Vimeo) and that it re-checks the block on save are EmbedBlockTests'.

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

const blocks = (page: Page) => page.getByTestId('embed-block')

/** Adds an «Эмбед» block from the block menu and gives it `link`. */
async function addEmbed(page: Page, link: string) {
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: /^Эмбед$/ }))
  const block = blocks(page).last()
  await block.getByTestId('embed-input').fill(link)
  await press(block.getByTestId('embed-submit'))
  return block
}

test.describe('блок «Эмбед»', () => {
  test.beforeEach(async ({ page }) => {
    // The service's player never leaves the machine: its frame gets a page of the test's own.
    await page.route('https://www.youtube-nocookie.com/**', (route) =>
      route.fulfill({ status: 200, contentType: 'text/html', body: '<!doctype html><p>player</p>' }),
    )
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  })

  test('ссылка YouTube становится эмбедом, чужая — карточкой; плеер грузится только по нажатию', async ({
    page,
  }) => {
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст до эмбеда')
    await page.keyboard.press('Enter')

    const video = await addEmbed(page, 'https://youtu.be/dQw4w9WgXcQ')
    await expect(video).toHaveAttribute('data-state', 'embed')
    await expect(video.getByTestId('embed-preview')).toContainText('YouTube')
    await expect(video.locator('iframe')).toHaveCount(0)

    // A link off the list becomes a «Ссылка-карточка» block in the embed's place (ADR-0144).
    await addEmbed(page, 'https://example.com/article')
    const card = page.getByTestId('link-card-block')
    await expect(card).toHaveAttribute('data-state', 'card')
    await expect(card.getByTestId('link-card-preview')).toContainText('Страница example.com')
    await expect(blocks(page)).toHaveCount(1)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const embed = post.getByTestId('post-block-embed').first()
    await expect(embed.getByTestId('embed-facade')).toBeVisible()
    await expect(post.locator('iframe')).toHaveCount(0)
    await expect(post.getByTestId('post-block-link')).toHaveAttribute('href', 'https://example.com/article')

    await press(embed.getByRole('button', { name: 'Загрузить содержимое YouTube' }))
    const frame = embed.getByTestId('embed-iframe')
    await expect(frame).toHaveAttribute('src', 'https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ')
    await expect(frame).toHaveAttribute(
      'sandbox',
      'allow-scripts allow-same-origin allow-presentation allow-popups',
    )
    await expect(frame).toHaveAttribute('referrerpolicy', 'strict-origin-when-cross-origin')
  })

  test('не ссылка — ошибка в блоке, которую исправляют в том же поле', async ({ page }) => {
    await press(page.locator('.ce-paragraph').first())
    const block = await addEmbed(page, 'просто текст')
    await expect(block).toHaveAttribute('data-state', 'error')
    await expect(block.getByRole('alert')).toHaveText(
      'Это не ссылка: нужен адрес, который начинается с https://',
    )

    await block.getByTestId('embed-input').fill('https://t.me/durov/1')
    await press(block.getByTestId('embed-submit'))
    await expect(block).toHaveAttribute('data-state', 'embed')
    await expect(block.getByTestId('embed-preview')).toContainText('Telegram')
  })
})
