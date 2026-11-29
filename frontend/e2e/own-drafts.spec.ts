import type { APIRequestContext, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The section «Черновики» (E04-11, FR-PROFILE, ADR-0132) in both profiles against the fake API (e2e/fake-api.mjs,
// which lists the drafts written from the same client address): the person's own drafts, last edited first, a row
// opening the editor, deleting only after the dialog confirms (and the browser's copies of the draft go too); the
// states «загрузка», «пусто», «ошибка»; a guest is asked to sign in. That nobody sees another author's drafts is tested
// by the backend (DraftListApiTests); the list's states one by one in tests/drafts/DraftList.spec.ts.
const fakeApi = 'http://127.0.0.1:3102'
const owner = '0195f3a0-0000-7000-8000-000000000001'
const token = `e30.${Buffer.from(JSON.stringify({ sub: owner })).toString('base64url')}.e30`

async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  return client
}

const bodyOf = (text: string) => ({
  version: 1,
  blocks: [{ id: 'p1', type: 'paragraph', data: { text } }],
})

// A draft written straight in the fake API from the client's address; an edit names the revision it was made from.
async function writeDraft(
  request: APIRequestContext,
  client: string,
  title: string,
  text: string,
  edit?: { id: string; revision: number },
): Promise<{ id: string; revision: number }> {
  const headers = { 'x-forwarded-for': client, authorization: `Bearer ${token}` }
  const data = { title, body: bodyOf(text), ...(edit ? { expectedRevision: edit.revision } : {}) }
  const response = edit
    ? await request.put(`${fakeApi}/api/v1/posts/${edit.id}`, { headers, data })
    : await request.post(`${fakeApi}/api/v1/posts`, { headers, data })
  expect(response.ok()).toBe(true)
  const saved = await response.json()
  return { id: saved.id, revision: saved.revision }
}

// The fake stamps edits in milliseconds: two writes a few milliseconds apart never share a time.
const later = () => new Promise((resolve) => setTimeout(resolve, 5))

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function openSection(page: Page) {
  if (isTouch()) {
    await page.goto('/menu')
    await waitForHydration(page)
    await press(page.getByTestId('menu-screen').getByRole('link', { name: 'Черновики' }))
    await page.waitForURL((url) => url.pathname === '/drafts')
  } else {
    await page.goto('/drafts')
    await waitForHydration(page)
  }
  return page.getByTestId('drafts')
}

const titles = (section: ReturnType<Page['getByTestId']>) => section.getByTestId('draft-title')

test.use({ actionTimeout: 10_000 })

test.describe('раздел «Черновики»', () => {
  test('свои черновики идут по дате правки, и строка открывает редактор', async ({ page, request }) => {
    const client = await asOwnClient(page)
    const first = await writeDraft(request, client, 'Первый', 'Начало первого')
    await later()
    await writeDraft(request, client, 'Второй', 'Начало второго')
    // The first draft is edited last, so it leads the section.
    await later()
    await writeDraft(request, client, 'Первый, исправленный', 'Правка', first)
    await signIn(page)
    const section = await openSection(page)

    await expect(titles(section)).toHaveText(['Первый, исправленный', 'Второй'])
    await expect(section.getByTestId('draft-excerpt')).toHaveText(['Правка', 'Начало второго'])
    await expectNoHorizontalScroll(page)

    await press(section.getByTestId('draft-open').first())
    await page.waitForURL((url) => url.pathname === '/write' && url.searchParams.get('draft') === first.id)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await expect(page.getByTestId('editor-title')).toHaveValue('Первый, исправленный')
  })

  test('удаление спрашивает подтверждение и стирает копии черновика в браузере', async ({
    page,
    request,
  }) => {
    const client = await asOwnClient(page)
    const kept = await writeDraft(request, client, 'Оставить', 'Этот остаётся')
    await later()
    const gone = await writeDraft(request, client, 'Удалить', 'Этот уходит')
    await signIn(page)
    const section = await openSection(page)
    await expect(titles(section)).toHaveText(['Удалить', 'Оставить'])
    await page.evaluate(
      ([goneId, keptId]) => {
        localStorage.setItem(`posts.draft.${goneId}:tab-a`, '{}')
        localStorage.setItem(`posts.draft.${goneId}:tab-b`, '{}')
        localStorage.setItem(`posts.draft.${keptId}:tab-a`, '{}')
      },
      [gone.id, kept.id],
    )

    const remove = section.getByRole('button', { name: 'Удалить черновик «Удалить»' })
    await press(remove)
    const dialog = page.getByRole('dialog', { name: 'Удалить черновик?' })
    await expect(dialog).toBeVisible()
    await press(dialog.getByRole('button', { name: 'Отмена' }))
    await expect(dialog).toBeHidden()
    await expect(titles(section)).toHaveText(['Удалить', 'Оставить'])

    await press(remove)
    const deleted = page.waitForResponse(
      (response) =>
        new URL(response.url()).pathname === '/bff/post' && response.request().method() === 'DELETE',
    )
    await press(page.getByTestId('draft-delete-confirm'))
    expect((await deleted).status()).toBe(204)

    await expect(titles(section)).toHaveText(['Оставить'])
    await expect(page.getByText('Черновик удалён')).toBeVisible()
    expect(
      await page.evaluate(() =>
        Object.keys(localStorage)
          .filter((key) => key.startsWith('posts.draft.'))
          .sort(),
      ),
    ).toEqual([`posts.draft.${kept.id}:tab-a`])
    const left = await request.get(`${fakeApi}/api/v1/posts/drafts`, {
      headers: { 'x-forwarded-for': client, authorization: `Bearer ${token}` },
    })
    expect((await left.json()).items.map((card: { id: string }) => card.id)).toEqual([kept.id])
  })

  test('пока список загружается, видны заглушки', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await writeDraft(request, client, 'Один', 'Текст')
    await signIn(page)
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/own-drafts**', async (route) => {
      await held
      await route.continue()
    })
    const section = await openSection(page)
    await expect(section.getByTestId('drafts-loading')).toBeVisible()
    release()
    await expect(titles(section)).toHaveText(['Один'])
  })

  test('гостю раздел предлагает войти', async ({ page }) => {
    await asOwnClient(page)
    await page.goto('/drafts')
    await waitForHydration(page)
    await expect(page.getByTestId('drafts-guest')).toContainText('Войдите, чтобы видеть свои черновики.')
    await expect(page.getByTestId('drafts-list')).toHaveCount(0)
  })
})

test.describe('раздел «Черновики»: сбой', () => {
  // The browser logs the failed request of the list; that one is expected here.
  test.use({ missingResources: ['/bff/own-drafts'] })

  test('сбой — ошибка с «Повторить», а без черновиков — пустое состояние', async ({ page }) => {
    await asOwnClient(page)
    await signIn(page)
    await page.route('**/bff/own-drafts**', (route) => route.fulfill({ status: 502, body: '{}' }))
    const section = await openSection(page)
    await expect(section).toContainText('Не удалось загрузить черновики.')

    await page.unroute('**/bff/own-drafts**')
    await press(section.getByTestId('drafts-retry'))
    await expect(section.getByTestId('drafts-empty')).toContainText('Черновиков нет.')
    await expect(section.getByTestId('drafts-write')).toHaveAttribute('href', '/write')
  })
})
