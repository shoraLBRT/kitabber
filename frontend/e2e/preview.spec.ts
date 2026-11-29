import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The preview of a post (E05-23, FR-EDITOR, ADR-0149) in both profiles against the fake API (e2e/fake-api.mjs):
// «Предпросмотр» saves the draft and frames its preview page, drawn by the post page's own components; on a computer
// «Телефон» narrows the frame to 390 px and the page inside lays out as on a phone, on a phone the preview simply takes
// the screen. The preview page itself: the author's draft only, no menu or action panel, links held back, noindex.
// The window's states are in tests/editor/PostPreview.spec.ts, the poll that cannot be voted in in poll-block.spec.

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function writeDraft(page: Page, title: string, text: string): Promise<void> {
  await page.goto('/write')
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await page.getByTestId('editor-title').fill(title)
  await press(page.locator('.ce-paragraph').last())
  await page.keyboard.type(text)
}

const previewFrame = (page: Page) => page.frameLocator('[data-testid="preview-frame"]')

test.describe('предпросмотр поста', () => {
  test('показывает сохранённый черновик так, как его нарисует страница поста', async ({ page }) => {
    await signIn(page)
    await writeDraft(page, 'Как будет выглядеть', 'Текст для предпросмотра.')

    // The draft is saved at once, without waiting for a pause in the writing.
    await press(page.getByTestId('editor-preview'))
    await expect(page.getByTestId('editor-save-state')).toHaveText('Черновик сохранён')
    const frame = previewFrame(page)
    const post = frame.getByTestId('post')
    await expect(post.getByTestId('post-title')).toHaveText('Как будет выглядеть')
    await expect(post.getByTestId('post-blocks')).toHaveText('Текст для предпросмотра.')
    await expect(post.getByTestId('post-draft')).toBeVisible()
    await expect(post.getByRole('button', { name: 'Меню поста' })).toHaveCount(0)
    await expect(post.getByRole('toolbar', { name: 'Действия с постом' })).toHaveCount(0)

    // A link of the post leads nowhere inside the preview.
    await post.getByTestId('post-author').click()
    await expect(post.getByTestId('post-title')).toBeVisible()

    // Closing the preview leaves the editor as it was.
    await press(
      page.getByRole('dialog', { name: 'Предпросмотр поста' }).getByRole('button', { name: 'Закрыть' }),
    )
    await expect(page.getByTestId('preview-frame')).toHaveCount(0)
    await expect(page.getByTestId('editor-title')).toHaveValue('Как будет выглядеть')
  })

  test('на компьютере переключается на вид телефона, на телефоне занимает экран', async ({ page }) => {
    await signIn(page)
    await writeDraft(page, 'Вид телефона', 'Узкая колонка.')
    await press(page.getByTestId('editor-preview'))
    const frame = page.getByTestId('preview-frame')
    await expect(previewFrame(page).getByTestId('post-title')).toHaveText('Вид телефона')
    const width = async () => (await frame.boundingBox())!.width

    if (isTouch()) {
      // Nothing to choose on a phone: the preview is the phone's own, as wide as the screen allows.
      await expect(page.getByTestId('preview-view-phone')).toBeHidden()
      expect(await width()).toBeGreaterThan(page.viewportSize()!.width - 64)
      return
    }

    const desktop = page.getByTestId('preview-view-desktop')
    const phone = page.getByTestId('preview-view-phone')
    await expect(desktop).toBeChecked()
    expect(await width()).toBeGreaterThan(1000)
    // The views are radio buttons: the arrow keys move between them.
    await desktop.focus()
    await page.keyboard.press('ArrowRight')
    await expect(phone).toBeChecked()
    await expect.poll(width).toBe(390)
    // The page inside sees a phone's width, so it lays out by its own phone rules.
    const inner = page.frame({ url: /\/write\/preview\// })!
    expect(await inner.evaluate(() => window.matchMedia('(max-width: 639px)').matches)).toBe(true)
    await page.keyboard.press('ArrowLeft')
    await expect(desktop).toBeChecked()
    await expect.poll(width).toBeGreaterThan(1000)
  })

  test('страница предпросмотра показывает только черновик автора и закрыта от поисковиков', async ({
    page,
  }) => {
    // A published post of someone else is not previewed here, for a guest as for anyone but the author.
    await page.goto('/write/preview/0195f3a0-0000-7000-8000-0000000000c1')
    await waitForHydration(page)
    await expect(page.getByTestId('post-not-found')).toBeVisible()
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute('content', 'noindex')
    await expect(page.getByTestId('post')).toHaveCount(0)
  })
})
