import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Editing a published post (E07-16, FR-POST, FR-EDITOR, ADR-0157) in both profiles against the fake API
// (e2e/fake-api.mjs): the author opens the post in the editor from the «…» menu; typing sends nothing to the server,
// «Сохранить» saves once and opens the post with the new text and «изменено», and the history of versions has the new
// version. An editor opened earlier in another tab is refused (409): its edit stays there and the post keeps the saved
// text; leaving that tab with the unsaved edit asks first. The rules of the editor (the browser's copy, the conflict,
// the field errors) are tested in tests/editor/PostEditor.spec.ts; the API's checks of an edit by the backend.

function asOwnClient(): Record<string, string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` }
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function openMenu(page: Page) {
  await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
  return isTouch()
    ? page.getByRole('dialog', { name: 'Меню поста' }).getByTestId('post-menu-sheet').getByRole('button')
    : page.getByRole('menu', { name: 'Меню поста' }).getByRole('menuitem')
}

async function append(page: Page, text: string): Promise<void> {
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.press('End')
  await page.keyboard.type(text)
}

test.use({ actionTimeout: 10_000 })

test.describe('правка опубликованного поста', () => {
  test('автор правит пост из меню «…» и сохраняет; устаревшая вкладка получает конфликт', async ({
    page,
    browser,
    baseURL,
  }) => {
    const client = asOwnClient()
    await page.setExtraHTTPHeaders(client)
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Коты любят спать.')
    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const address = new URL(page.url()).pathname
    const id = address.split('/').pop()!
    await waitForHydration(page)

    // Another tab opens the editor of the same post before the edit is saved: it is stale from then on.
    const stale = await page.context().newPage()
    await stale.setExtraHTTPHeaders(client)
    await stale.goto(`/write?post=${id}`)
    await waitForHydration(stale)
    await expect(stale.getByTestId('editor-publish')).toHaveText('Сохранить')

    const saves: string[] = []
    page.on('request', (request) => {
      if (request.method() === 'PUT' && /\/bff\/(draft|post-edit)/.test(request.url()))
        saves.push(request.url())
    })
    await press((await openMenu(page)).filter({ hasText: 'Редактировать' }))
    await page.waitForURL((url) => url.pathname === '/write' && url.searchParams.get('post') === id)
    await waitForHydration(page)
    await expect(page.locator('.ce-paragraph').first()).toHaveText('Коты любят спать.')
    await append(page, ' И мурчать.')
    await expect(page.getByTestId('editor-save-state')).toHaveText(/несохранённые правки/)
    // Typing writes nothing to the server, not even after the drafts' autosave delay.
    await page.waitForTimeout(2000)
    expect(saves).toEqual([])

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL((url) => url.pathname === address)
    expect(saves).toHaveLength(1)
    await waitForHydration(page)
    await expect(page.getByTestId('post-blocks')).toContainText('Коты любят спать. И мурчать.')
    await expect(page.getByTestId('post-edited')).toHaveText(/изменено/)

    // The history has the new version: the first publication and the edit.
    await press((await openMenu(page)).filter({ hasText: 'История версий' }))
    const history = page.getByRole('dialog', { name: 'История версий' })
    await expect(history.getByTestId('post-version')).toHaveCount(2)
    await expect(history.getByTestId('post-version').first()).toContainText('Версия 2')
    await page.keyboard.press('Escape')

    // The stale tab's edit is refused and kept there; the post keeps the saved text.
    await append(stale, ' Из старой вкладки.')
    await press(stale.getByTestId('editor-publish'))
    await expect(stale.getByTestId('editor-edit-conflict')).toContainText('Пост изменили в другой вкладке')
    await expect(stale.getByTestId('editor-edit-current')).toHaveAttribute('href', address)
    await expect(stale.locator('.ce-paragraph').first()).toContainText('Из старой вкладки.')

    // Leaving it with the unsaved edit asks first; staying keeps the editor.
    const asked: string[] = []
    stale.once('dialog', (dialog) => {
      asked.push(dialog.message())
      void dialog.dismiss()
    })
    await press(stale.getByTestId('editor-close'))
    await expect.poll(() => asked).toEqual(['Уйти без сохранения? Правка останется только в этом браузере.'])
    expect(new URL(stale.url()).searchParams.get('post')).toBe(id)
    await stale.close()

    // A guest reads the saved edit with «изменено», not the stale one.
    const guest = await browser.newPage()
    await guest.goto(new URL(address, baseURL).href)
    await expect(guest.getByTestId('post-blocks')).toContainText('И мурчать.')
    await expect(guest.getByTestId('post-blocks')).not.toContainText('Из старой вкладки.')
    await expect(guest.getByTestId('post-edited')).toHaveText(/изменено/)
    await guest.close()
  })

  test('чужой пост в редакторе не открывается', async ({ page }) => {
    await page.setExtraHTTPHeaders(asOwnClient())
    await page.goto('/write?post=0195f3a0-0000-7000-8000-00000000ffff')
    await waitForHydration(page)
    await expect(page.getByTestId('edit-missing')).toBeVisible()
    await expect(page.getByTestId('editor-window')).toHaveCount(0)
  })
})
