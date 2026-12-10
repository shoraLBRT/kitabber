import type { Locator, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// A moderator's sanctions of comments (E15-04b, FR-MOD, ADR-0225) in both profiles against the fake API
// (e2e/fake-api.mjs), which keeps them per client address: from the «…» menu a moderator deletes Борис's comment with a
// reason and its replies stay, hides a thread with its replies, finds both gone after a reload, and gives them back from
// «Скрыто модерацией». The focus goes to that list when the comment goes, and to the comment when it comes back. A
// reader who moderates nothing sees none of it. The server's rules are tested by the backend (CommentSanctionApiTests),
// the menu's items and the list by tests/comments/CommentSanctions.spec.ts.
const api = 'http://127.0.0.1:3102'
const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

async function signIn(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  return client
}

const thread = (comments: Locator, text: string, level = 1) =>
  comments.locator(`[data-testid="comment"][aria-level="${level}"]`).filter({ hasText: text }).first()

async function openMenu(page: Page, comment: Locator) {
  await press(comment.locator(':scope > .comment__head').getByRole('button', { name: 'Меню комментария' }))
  return isTouch()
    ? page
        .getByRole('dialog', { name: 'Меню комментария' })
        .getByTestId('comment-menu-sheet')
        .getByRole('button')
    : page.getByRole('menu', { name: 'Меню комментария' }).getByRole('menuitem')
}

/** axe, besides «К следующему новому» of a repeated opening, which has its own task (#619). */
async function problems(page: Page): Promise<string[]> {
  return (await axeProblems(page)).filter((problem) => !problem.endsWith('.comments__next-new'))
}

test.use({ actionTimeout: 10_000 })

test('модератор удаляет комментарий и скрывает ветку с причиной, затем возвращает их', async ({
  page,
  request,
}) => {
  const client = await signIn(page)
  await page.goto(titled)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  const tree = comments.getByTestId('comment-tree')
  const second = thread(comments, 'Вторая ветка')
  const before = await openMenu(page, second)
  await expect(before.first()).toBeVisible()
  await expect(before.filter({ hasText: 'Удалить как модератор' })).toHaveCount(0)
  await page.keyboard.press('Escape')

  expect((await request.post(`${api}/__comment-moderator?client=${client}`)).status()).toBe(204)
  await page.reload()
  await waitForHydration(page)
  const list = page.getByTestId('comment-sanctions')
  const summary = list.locator('summary')
  await expect(second).toBeVisible()
  await expect(list).toHaveCount(0)

  // Cancelled: nothing changes and the focus is back on the menu.
  await press((await openMenu(page, second)).filter({ hasText: 'Удалить как модератор' }))
  const dialog = page.getByRole('dialog', { name: 'Удалить комментарий как модератор?' })
  await expect(dialog).toBeVisible()
  await expectNoHorizontalScroll(page)
  expect(await problems(page), 'axe').toEqual([])
  await page.keyboard.press('Escape')
  await expect(dialog).toBeHidden()
  await expect(
    second.locator(':scope > .comment__head').getByRole('button', { name: 'Меню комментария' }),
  ).toBeFocused()

  // The comment alone: its replies stay under the stub.
  await press((await openMenu(page, second)).filter({ hasText: 'Удалить как модератор' }))
  await press(dialog.getByRole('button', { name: 'Удалить' }))
  await expect(dialog.getByText('Выберите причину.')).toBeVisible()
  await dialog.getByLabel('Причина').selectOption('spam')
  await dialog.getByRole('textbox', { name: 'Слова автору' }).fill('Реклама')
  await press(dialog.getByRole('button', { name: 'Удалить' }))
  await expect(dialog).toBeHidden()
  await expect(summary).toHaveText('Скрыто модерацией · 1')
  await expect(summary).toBeFocused()
  await expect(tree.getByText('Вторая ветка', { exact: true })).toHaveCount(0)
  await expect(comments.getByText('Ещё ответ во второй ветке')).toBeVisible()

  // A thread with every reply.
  await press(
    (await openMenu(page, thread(comments, 'Второй уровень', 2))).filter({ hasText: 'Скрыть ветку' }),
  )
  const hide = page.getByRole('dialog', { name: 'Скрыть ветку?' })
  await hide.getByLabel('Причина').selectOption('abuse')
  await press(hide.getByRole('button', { name: 'Скрыть' }))
  await expect(summary).toHaveText('Скрыто модерацией · 2')
  await expect(tree.getByText('Второй уровень')).toHaveCount(0)
  await expect(comments.getByText('Первый уровень')).toBeVisible()

  await page.reload()
  await waitForHydration(page)
  await expect(summary).toHaveText('Скрыто модерацией · 2')
  await expect(tree.getByText('Второй уровень')).toHaveCount(0)
  await summary.focus()
  await page.keyboard.press('Enter')
  const deleted = list.getByTestId('comment-sanction').filter({ hasText: 'Вторая ветка' })
  await expect(deleted).toContainText('Причина: Спам и обман. Реклама')
  await expectNoHorizontalScroll(page)
  expect(await problems(page), 'axe').toEqual([])

  await press(deleted.getByRole('button', { name: 'Вернуть' }))
  await expect(page.getByText('Решение отменено')).toBeVisible()
  await expect(summary).toHaveText('Скрыто модерацией · 1')
  await expect(second).toBeVisible()
  await expect(
    second.locator(':scope > .comment__head').getByRole('button', { name: 'Меню комментария' }),
  ).toBeFocused()

  await press(list.getByRole('button', { name: 'Вернуть' }))
  await expect(list).toHaveCount(0)
  await expect(tree.getByText('Второй уровень')).toBeVisible()
})

test('модератор платформы удаляет гостевой комментарий по запросу автора насовсем (E19-18)', async ({
  page,
  request,
}) => {
  const client = await signIn(page)
  expect((await request.post(`${api}/__comment-moderator?client=${client}`)).status()).toBe(204)
  await page.goto(titled)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  const guest = thread(comments, 'Комментарий из обсуждения канала')
  await expect(guest).toBeVisible()
  // A native comment has no such item: its author deletes it.
  const native = await openMenu(page, thread(comments, 'Вторая ветка'))
  await expect(native.first()).toBeVisible()
  await expect(native.filter({ hasText: 'Удалить по запросу автора' })).toHaveCount(0)
  await page.keyboard.press('Escape')

  await press((await openMenu(page, guest)).filter({ hasText: 'Удалить по запросу автора' }))
  const dialog = page.getByRole('dialog', { name: 'Удалить комментарий по запросу автора?' })
  await expect(dialog).toBeVisible()
  await expect(dialog).toContainText('сотрутся насовсем')
  await press(dialog.getByRole('button', { name: 'Удалить насовсем' }))
  await expect(dialog.getByText('Напишите, откуда пришёл запрос.')).toBeVisible()
  await expectNoHorizontalScroll(page)
  expect(await problems(page), 'axe').toEqual([])
  await dialog
    .getByRole('textbox', { name: 'Откуда пришёл запрос' })
    .fill('Письмо на адрес для запросов, автор подтвердил аккаунт')
  await press(dialog.getByRole('button', { name: 'Удалить насовсем' }))
  await expect(dialog).toBeHidden()
  await expect(page.getByTestId('toasts-polite')).toContainText('Комментарий удалён по запросу автора')
  await expect(comments.getByText('Комментарий из обсуждения канала')).toHaveCount(0)

  // It does not come back after a reload, and nothing is offered to give it back.
  await page.reload()
  await waitForHydration(page)
  await expect(comments.getByText('Комментарий из обсуждения канала')).toHaveCount(0)
  await expect(page.getByTestId('comment-sanctions')).toHaveCount(0)
})
