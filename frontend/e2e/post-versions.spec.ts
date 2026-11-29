import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The history of versions (E07-09, FR-POST, ADR-0156) in both profiles against the fake API (e2e/fake-api.mjs): the
// author publishes a post, takes it off, changes it in the editor and publishes it again; readers then see «изменено»
// by the date. The author opens «История версий» from the «…» menu: two versions, the newest with what changed. The
// author brings the first one back: it is a new, third version, and the page shows its text. The rules (autosaves
// make no versions, the cap, polls) are tested by the backend (PostVersionApiTests, PollApiTests); the dialog's states
// in tests/post/versions.spec.ts.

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

async function openHistory(page: Page) {
  const items = await openMenu(page)
  await press(items.filter({ hasText: 'История версий' }))
  const dialog = page.getByRole('dialog', { name: 'История версий' })
  await expect(dialog).toBeVisible()
  return dialog
}

test.use({ actionTimeout: 10_000 })

test.describe('история версий', () => {
  test('автор видит версии и разницу, возвращает первую новой версией; читатель видит «изменено»', async ({
    page,
    browser,
    baseURL,
  }) => {
    await asOwnClient(page)
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Коты любят спать.')
    await publish(page)
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const address = new URL(page.url()).pathname
    const id = address.split('/').pop()!
    await waitForHydration(page)
    await expect(page.getByTestId('post-edited')).toHaveCount(0)

    // Taken off, changed in the editor and published again: the second version.
    await press((await openMenu(page)).filter({ hasText: 'Снять с публикации' }))
    await press(
      page
        .getByRole('dialog', { name: 'Снять пост с публикации?' })
        .getByRole('button', { name: 'Снять с публикации' }),
    )
    await expect(page.getByTestId('post-draft')).toHaveText('снят с публикации')
    await page.goto(`/write?draft=${id}`)
    await waitForHydration(page)
    const paragraph = page.locator('.ce-paragraph').first()
    await expect(paragraph).toHaveText('Коты любят спать.')
    await press(paragraph)
    await page.keyboard.press('End')
    await page.keyboard.type(' И мурчать.')
    await publish(page)
    await page.waitForURL((url) => url.pathname === address)
    await waitForHydration(page)
    await expect(page.getByTestId('post-edited')).toHaveText(/изменено/)

    const dialog = await openHistory(page)
    const versions = dialog.getByTestId('post-version')
    await expect(versions).toHaveCount(2)
    await expect(versions.first()).toContainText('Версия 2')
    await expect(versions.first()).toContainText('повторная публикация')
    await expect(versions.last()).toContainText('Версия 1')
    const change = dialog.getByTestId('post-version-change')
    await expect(change).toHaveAttribute('data-kind', 'changed')
    await expect(change.locator('ins')).toContainText('И мурчать.')
    await expectNoHorizontalScroll(page)

    await press(versions.last())
    await press(dialog.getByTestId('post-version-restore'))
    await expect(dialog).toContainText('Вернуть версию 1?')
    await press(dialog.getByTestId('post-version-restore-confirm'))
    await expect(page.getByText('Версия 1 возвращена')).toBeVisible()
    await expect(dialog).toBeHidden()
    await expect(page.getByTestId('post-blocks')).toContainText('Коты любят спать.')
    await expect(page.getByTestId('post-blocks')).not.toContainText('И мурчать.')

    const again = await openHistory(page)
    await expect(again.getByTestId('post-version')).toHaveCount(3)
    await expect(again.getByTestId('post-version').first()).toContainText('возврат версии 1')
    await page.keyboard.press('Escape')

    // A guest sees the mark.
    const guest = await browser.newPage()
    await guest.goto(new URL(address, baseURL).href)
    await expect(guest.getByTestId('post-edited')).toHaveText(/изменено/)
    await guest.close()
  })
})
