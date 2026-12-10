import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// Taking a post off (E07-08, FR-POST, ADR-0155) in both profiles against the fake API (e2e/fake-api.mjs): the author
// takes their published post off from the «…» menu after a dialog confirms; the page stays as their draft marked
// «снят с публикации», a guest gets 410 at the address, the post is in «Черновики» again with its mark, and publishing
// it again from the editor opens it at the same address. That it leaves the feeds and search, and that no one is
// notified twice, is tested by the backend (UnpublishApiTests, SearchIndexingTests); the menu item and the dialog's
// failure in tests/post/PostMenu.spec.ts.

async function asOwnClient(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** Opens the menu and gives its items: the menu items on a wide screen, the buttons of the sheet on a phone. */
async function openMenu(page: Page) {
  await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
  return isTouch()
    ? page.getByRole('dialog', { name: 'Меню поста' }).getByTestId('post-menu-sheet').getByRole('button')
    : page.getByRole('menu', { name: 'Меню поста' }).getByRole('menuitem')
}

async function publish(page: Page): Promise<void> {
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(page.getByTestId('editor-publish'))
}

const confirmDialog = (page: Page) => page.getByRole('dialog', { name: 'Снять пост с публикации?' })

test.use({ actionTimeout: 10_000 })

test.describe('снятие с публикации', () => {
  test('автор снимает пост, гость получает 410, пост в черновиках и публикуется снова по тому же адресу', async ({
    page,
    request,
    browser,
    baseURL,
  }) => {
    await asOwnClient(page)
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Пост, который снимут.')
    await publish(page)
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const address = new URL(page.url()).pathname
    const id = address.split('/').pop()!
    await waitForHydration(page)

    const items = await openMenu(page)
    await expect(items).toHaveText([
      'Редактировать',
      'Закрепить в блоге',
      'История версий',
      'Статистика',
      'Соавтор',
      'Снять с публикации',
      'Отписаться от треда',
      'Удалить',
    ])
    await press(items.filter({ hasText: 'Снять с публикации' }))
    await expect(confirmDialog(page)).toBeVisible()
    await expectNoHorizontalScroll(page)
    await press(confirmDialog(page).getByRole('button', { name: 'Снять с публикации' }))
    await expect(page.getByText('Пост снят с публикации и лежит в черновиках')).toBeVisible()
    await expect(confirmDialog(page)).toBeHidden()
    await expect(page.getByTestId('post-draft')).toHaveText('снят с публикации')
    await expect(page).toHaveURL(new RegExp(`${address}$`))

    // A guest (no session) gets 410 with the page that says so.
    const gone = await request.get(address, { maxRedirects: 0 })
    expect(gone.status()).toBe(410)
    expect(await gone.text()).toContain('Пост снят с публикации')
    // In a browser of its own: the 410 load is the failure the browser logs, and this page is not watched for it.
    const guest = await browser.newPage()
    await guest.goto(new URL(address, baseURL).href)
    await expect(guest.getByTestId('post-gone')).toContainText('Пост снят с публикации')
    await guest.close()

    await page.goto('/drafts')
    await waitForHydration(page)
    const row = page.getByTestId('draft').filter({ hasText: 'Пост, который снимут.' })
    await expect(row.getByTestId('draft-unpublished')).toHaveText('Снят с публикации')

    await page.goto(`/write?draft=${id}`)
    await waitForHydration(page)
    await expect(page.locator('.ce-paragraph').first()).toHaveText('Пост, который снимут.')
    await publish(page)
    await page.waitForURL((url) => url.pathname === address)
    await expect(page.getByTestId('post-date')).toBeVisible()
    expect((await request.get(address, { maxRedirects: 0 })).status()).toBe(200)
  })
})
