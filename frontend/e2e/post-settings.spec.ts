import type { Browser, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The settings of publishing (E05-24, FR-EDITOR, ADR-0150) in both profiles against the fake API (e2e/fake-api.mjs):
// the author adds the post's own cover and closes the comments in the editor; the published post's page gives the
// cover to link previews (og:image, rendered on the server), and a reader finds the form closed with the reason while
// the author still writes. The server's own checks are tested by the backend (PostSettingsApiTests,
// CommentPermissionApiTests); the editor's and the card's states by PostSettings.spec and FeedCard.spec.

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function picture(page: Page) {
  const base64 = await page.evaluate(() => {
    const canvas = document.createElement('canvas')
    canvas.width = 120
    canvas.height = 63
    const context = canvas.getContext('2d')!
    context.fillStyle = '#36c'
    context.fillRect(0, 0, 120, 63)
    return canvas.toDataURL('image/jpeg').split(',')[1]!
  })
  return { name: 'cover.jpg', mimeType: 'image/jpeg', buffer: Buffer.from(base64, 'base64') }
}

// A reader of the same client address who is not signed in, on the same screen size.
async function guest(browser: Browser, page: Page): Promise<Page> {
  const context = await browser.newContext({
    viewport: page.viewportSize() ?? undefined,
    extraHTTPHeaders: { 'x-forwarded-for': '127.0.0.1' },
  })
  return context.newPage()
}

test.describe('параметры публикации', () => {
  test('своя обложка идёт в превью ссылки, а закрытые комментарии видны читателю с причиной', async ({
    page,
    browser,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await page.getByTestId('editor-cover-input').setInputFiles(await picture(page))
    await expect(page.getByTestId('editor-cover-picture')).toBeVisible()
    await expect(page.getByTestId('editor-cover-add')).toHaveText('Заменить обложку')

    const comments = page.getByTestId('editor-comments').getByRole('button')
    await expect(comments).toHaveAttribute('aria-label', 'Комментарии: все. Кто может комментировать')
    await press(comments)
    await press(page.getByRole('menuitem', { name: 'никто' }))
    await expect(comments).toHaveAttribute('aria-label', 'Комментарии: никто. Кто может комментировать')

    await page.getByTestId('editor-title').fill('Пост с обложкой')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст поста с обложкой.')
    await press(page.getByTestId('editor-publish'))

    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}/)
    await expect(page.getByTestId('post')).toContainText('Текст поста с обложкой.')
    // The author still writes under the post closed to everyone else.
    await expect(page.getByTestId('comments-closed')).toHaveCount(0)
    const path = new URL(page.url()).pathname

    // The preview of a link is in the page the server renders: the cover's 1200 by 630 JPEG on an absolute link.
    const reader = await guest(browser, page)
    const html = await (await reader.request.get(path)).text()
    expect(html).toMatch(
      /property="og:image" content="http:\/\/127\.0\.0\.1:\d+\/__images\/[0-9a-f-]+-og\.jpg"/,
    )
    expect(html).toContain('property="og:image:width" content="1200"')
    expect(html).toContain('property="og:title" content="Пост с обложкой"')

    await reader.goto(path)
    await expect(reader.getByTestId('comments-closed')).toHaveText('Автор закрыл комментарии к этому посту.')
    await expect(reader.getByTestId('comment-form-open')).toHaveCount(0)
    await reader.context().close()
  })

  // E09-14 (ADR-0166): the blog's default is what a new post starts with; the post may still choose its own.
  test('новый пост открывается с выбором комментирования из настроек блога', async ({ page }) => {
    // Its own client address: the fake API keeps the default per address, apart from the tests running alongside.
    const octet = () => Math.floor(Math.random() * 254) + 1
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
    await signIn(page)
    await page.goto('/settings/blog')
    await waitForHydration(page)
    const select = page.getByTestId('comment-default-select')
    await expect(select).toHaveValue('everyone')
    await select.selectOption('subscribers')
    await expect(page.getByText('Изменения сохранены')).toBeVisible()

    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    const comments = page.getByTestId('editor-comments').getByRole('button')
    await expect(comments).toHaveAttribute('aria-label', 'Комментарии: подписчики. Кто может комментировать')
    await press(comments)
    await press(page.getByRole('menuitem', { name: 'все' }))
    await expect(comments).toHaveAttribute('aria-label', 'Комментарии: все. Кто может комментировать')
  })
})
