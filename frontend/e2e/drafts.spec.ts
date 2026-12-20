import type { Page } from '@playwright/test'
import { expect, press, signIn, test, waitForHydration } from './fixtures'

// Drafts with autosave (E05-22, FR-EDITOR, ADR-0131) in both profiles against the fake API (e2e/fake-api.mjs): the
// text reaches the server within seconds, a closed tab opened again finds it, and two tabs of one draft lose nothing —
// the later one keeps its text as a separate draft. The editor's states are tested by PostEditor.spec and
// draft-autosave.spec, the server's revisions by PostApiTests. A closed tab "opened again" is a new page in the same
// context, as the browser does it; a page is never reloaded.

async function openEditor(page: Page, path = '/write'): Promise<void> {
  await page.goto(path)
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
}

async function typeText(page: Page, text: string): Promise<void> {
  await press(page.locator('.ce-paragraph').last())
  await page.keyboard.press('End')
  await page.keyboard.type(text)
}

/** Types the text and waits until the server keeps all of it: «Черновик сохранён» may still be about an earlier save. */
async function typeAndSave(page: Page, text: string): Promise<void> {
  const saved = page.waitForResponse(
    async (response) =>
      response.url().includes('/bff/draft') &&
      response.request().method() === 'PUT' &&
      (response.request().postData() ?? '').includes(text.trim()) &&
      response.ok() &&
      (await response.json()).status === 'saved',
  )
  await typeText(page, text)
  await saved
}

const saveState = (page: Page) => page.getByTestId('editor-save-state')
const draftAddress = /\/write\?draft=[0-9a-f-]{36}$/

async function forgetBrowserCopies(page: Page): Promise<void> {
  await page.evaluate(() =>
    Object.keys(localStorage)
      .filter((key) => key.startsWith('posts.draft'))
      .forEach((key) => localStorage.removeItem(key)),
  )
}

test.describe('черновики с автосохранением', () => {
  test.beforeEach(async ({ page }) => {
    await signIn(page)
    await openEditor(page)
  })

  test('текст сохраняется на сервере за несколько секунд и открывается снова', async ({ page }) => {
    await page.getByTestId('editor-title').fill('Черновик на сервере')
    await typeText(page, 'Пишу и не нажимаю «Опубликовать».')

    await expect(saveState(page)).toHaveText('Черновик сохранён')
    await expect(page).toHaveURL(draftAddress)
    const address = page.url()
    // Without the browser's copy the text can only come from the server.
    await forgetBrowserCopies(page)
    await page.close()

    const again = await page.context().newPage()
    await openEditor(again, address)
    await expect(again.getByTestId('editor-title')).toHaveValue('Черновик на сервере')
    await expect(again.locator('.ce-paragraph').first()).toHaveText('Пишу и не нажимаю «Опубликовать».')
  })

  test('закрытая вкладка, открытая снова, находит текст, который не успел уйти на сервер', async ({
    page,
  }) => {
    await typeText(page, 'Закрыла вкладку сразу.')
    await expect
      .poll(() =>
        page.evaluate(() =>
          Object.keys(localStorage)
            .filter((key) => key.startsWith('posts.draft.new:'))
            .map((key) => localStorage.getItem(key))
            .join(''),
        ),
      )
      .toContain('Закрыла вкладку сразу.')
    await page.close()

    const again = await page.context().newPage()
    await openEditor(again)
    await expect(again.locator('.ce-paragraph').first()).toHaveText('Закрыла вкладку сразу.')
    // The text the browser kept goes to the server then.
    await expect(saveState(again)).toHaveText('Черновик сохранён')
    await expect(again).toHaveURL(draftAddress)
  })

  test('конфликт двух вкладок не теряет данные: вторая сохраняет свою версию отдельным черновиком', async ({
    page,
  }) => {
    await typeText(page, 'Общее начало.')
    await expect(saveState(page)).toHaveText('Черновик сохранён')
    await expect(page).toHaveURL(draftAddress)
    const shared = page.url()

    const second = await page.context().newPage()
    await openEditor(second, shared)
    await expect(second.locator('.ce-paragraph').first()).toHaveText('Общее начало.')

    // The first tab saves on; the second one was opened before that and now writes from the older revision.
    await page.bringToFront()
    await typeAndSave(page, ' Из первой вкладки.')
    await expect(saveState(page)).toHaveAttribute('data-state', 'saved')
    await second.bringToFront()
    await typeAndSave(second, ' Из второй вкладки.')

    const notice = second.getByTestId('editor-draft-forked')
    await expect(notice).toContainText('Ваша версия сохранена отдельным черновиком')
    const original = new URL(shared).searchParams.get('draft')
    await expect(second.getByTestId('editor-draft-other')).toHaveAttribute('href', `/write?draft=${original}`)
    // The old address is a draft's address too, so the change is waited for before the new one is read.
    await expect(second).not.toHaveURL(shared)
    await expect(second).toHaveURL(draftAddress)
    const forked = second.url()
    await forgetBrowserCopies(second)
    await page.close()
    await second.close()

    // Both versions are on the server.
    const first = await second.context().newPage()
    await openEditor(first, shared)
    await expect(first.locator('.ce-paragraph').first()).toHaveText('Общее начало. Из первой вкладки.')
    const other = await first.context().newPage()
    await openEditor(other, forked)
    await expect(other.locator('.ce-paragraph').first()).toHaveText('Общее начало. Из второй вкладки.')
  })

  test('две вкладки, закрытые до сохранения, не теряют ни одного текста', async ({ page }) => {
    await typeText(page, 'Общее начало.')
    await expect(saveState(page)).toHaveText('Черновик сохранён')
    await expect(page).toHaveURL(draftAddress)
    const shared = page.url()
    const second = await page.context().newPage()
    await openEditor(second, shared)

    // The server takes neither save: both texts wait in the browser, each tab in its own record.
    const offline = (tab: Page) =>
      tab.route('**/bff/draft**', (route) =>
        route.request().method() === 'PUT' ? route.fulfill({ json: { status: 'error' } }) : route.continue(),
      )
    await offline(page)
    await offline(second)
    await second.bringToFront()
    await typeText(second, ' Из второй вкладки.')
    await expect(saveState(second)).toHaveAttribute('data-state', 'failed')
    await page.bringToFront()
    await typeText(page, ' Из первой вкладки.')
    await expect(saveState(page)).toHaveAttribute('data-state', 'failed')
    const records = () =>
      page.evaluate(() => Object.keys(localStorage).filter((key) => key.startsWith('posts.draft')).length)
    expect(await records()).toBe(2)
    await page.close()
    await second.close()

    // The newest text comes back into the editor, the other one goes to the server as a draft of its own.
    const again = await second.context().newPage()
    const apart = again.waitForResponse(
      (response) =>
        response.url().includes('/bff/draft') &&
        response.request().method() === 'PUT' &&
        (response.request().postData() ?? '').includes('Из второй вкладки.') &&
        response.ok(),
    )
    await openEditor(again, shared)
    await expect(again.locator('.ce-paragraph').first()).toHaveText('Общее начало. Из первой вкладки.')
    expect(await (await apart).json()).toMatchObject({ status: 'saved' })
    await expect(saveState(again)).toHaveText('Черновик сохранён')
    await expect
      .poll(() =>
        again.evaluate(() => Object.keys(localStorage).filter((key) => key.startsWith('posts.draft')).length),
      )
      .toBe(0)
  })
})
