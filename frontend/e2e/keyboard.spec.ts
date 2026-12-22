import type { Page } from '@playwright/test'
import { axeProblems, tabTo } from './accessibility'
import { expect, isTouch, test, waitForHydration } from './fixtures'

// The key scenarios with the keyboard alone (E02-11, FR-UI) in both profiles, a phone with a keyboard included: nothing
// here is pressed with the mouse or a finger. What opens takes the focus, keeps it, closes on Escape and gives the focus
// back; what changes under the focus does not lose it. Every window that opens is checked by axe in both themes, as the
// screens are in e2e/accessibility.spec.ts. The keys of the editor's blocks are in e2e/editor.spec.ts and
// e2e/editor-shortcuts.spec.ts, the arrows and the zoom of the photo viewer in e2e/image-viewer.spec.ts.

const ownPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const post = '/u/boris/0195f3a0-0000-7000-8000-0000000000cc'
const photos = '/u/anna/0195f3a0-0000-7000-8000-0000000000ca'
const dialog = '/messages/0195f3a0-0000-7000-8000-00000000d001'

async function signIn(page: Page): Promise<void> {
  // A client of its own: the fake API keeps the likes, the subscriptions and the messages per address.
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

async function open(page: Page, path: string): Promise<void> {
  await page.goto(path)
  await waitForHydration(page)
}

/** The focus is inside and stays there through more Tabs than the window has stops, forward and back. */
async function expectTrapped(page: Page, name: string): Promise<void> {
  const window = page.getByRole('dialog', { name })
  await expect(window).toBeVisible()
  const inside = () => window.evaluate((element) => element.contains(document.activeElement))
  await expect.poll(inside).toBe(true)
  const stops = await window.locator('a, button, input, textarea, [tabindex="0"]').count()
  for (const key of ['Tab', 'Shift+Tab'])
    for (let presses = 0; presses <= stops; presses++) {
      await page.keyboard.press(key)
      expect(await inside(), `${key} stays in «${name}»`).toBe(true)
    }
}

test.use({ actionTimeout: 10_000 })

test('первый Tab ведёт к ссылке «Перейти к содержимому», она — мимо шапки и меню', async ({ page }) => {
  await open(page, '/new')
  await page.keyboard.press('Tab')
  const skip = page.getByRole('link', { name: 'Перейти к содержимому' })
  await expect(skip).toBeFocused()
  await expect(skip).toBeInViewport()
  await page.keyboard.press('Enter')
  await expect(page.locator('#content')).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(page.locator('#content :focus')).toHaveCount(1)
})

test('переход на другую страницу объявляется, фокус встаёт в её содержимое', async ({ page }) => {
  await open(page, '/new')
  const said = page.getByTestId('route-announcer')
  await expect(said).toHaveText('')
  const title = page.getByTestId('feed-card-title').first()
  const name = await title.innerText()
  await tabTo(page, title)
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('post')).toBeVisible()
  await expect(said).toHaveText(name)
  await expect(page.locator('#content')).toBeFocused()

  // A link that stays on the page keeps the focus.
  const item = page.getByTestId(isTouch() ? 'tab-bar' : 'shell-nav').locator('[data-nav="rating"]')
  await tabTo(page, item, 'Shift+Tab')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => url.pathname === '/rating')
  await expect(said).toHaveText('Рейтинг')
  await expect(item).toBeFocused()
})

// The post's title comes with its data, after the page is drawn: on a slow connection, long after (#604).
test('название поста, который загружается медленно, объявляется, когда оно известно', async ({ page }) => {
  await page.route('**/bff/post?*', async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 600))
    await route.continue()
  })
  await open(page, '/new')
  const said = page.getByTestId('route-announcer')
  const title = page.getByTestId('feed-card-title').first()
  const name = await title.innerText()
  await tabTo(page, title)
  await page.keyboard.press('Enter')
  await expect(said).toHaveText('Пост')
  await expect(page.locator('#content')).toBeFocused()
  await expect(said).toHaveText(name)
  await expect(page.locator('#content')).toBeFocused()
})

test('поиск, уведомления и меню профиля открываются, закрываются по Escape и возвращают фокус', async ({
  page,
}) => {
  await signIn(page)
  await open(page, '/about')
  const header = page.getByTestId('shell-header')

  const search = header.getByRole('button', { name: 'Поиск' })
  await tabTo(page, search)
  await page.keyboard.press('Enter')
  await expectTrapped(page, 'Поиск')
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(search).toBeFocused()
  // Phones have the bell and the profile in the bottom bar and on «Меню», as links.
  if (isTouch()) return

  const bell = header.getByTestId('notifications-bell')
  await tabTo(page, bell)
  await page.keyboard.press('Enter')
  await expect(bell).toHaveAttribute('aria-expanded', 'true')
  await expect(header.getByTestId('notification-list')).toHaveAttribute('aria-busy', 'false')
  expect(await axeProblems(page)).toEqual([])
  await tabTo(page, header.getByTestId('notification-list').getByRole('link').first())
  await page.keyboard.press('Escape')
  await expect(bell).toHaveAttribute('aria-expanded', 'false')
  await expect(bell).toBeFocused()

  const profile = header.getByRole('button', { name: /^Меню профиля/ })
  await tabTo(page, profile)
  await page.keyboard.press('ArrowDown')
  const items = page.getByRole('menuitem')
  await expect(items.first()).toBeFocused()
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('End')
  await expect(items.last()).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(items).toHaveCount(0)
  await expect(profile).toBeFocused()
})

test('реакция ставится, выбирается из набора и снимается, фокус остаётся на месте', async ({ page }) => {
  await signIn(page)
  await open(page, post)
  const row = page.getByRole('toolbar', { name: 'Действия с постом' }).getByTestId('reaction-row')
  const like = row.getByTestId('post-like')
  await tabTo(page, like)
  await page.keyboard.press('Space')
  await expect(like).toHaveAttribute('aria-pressed', 'true')
  await expect(like).toBeFocused()

  const choose = row.getByRole('button', { name: 'Выбрать реакцию' })
  await tabTo(page, choose)
  await page.keyboard.press('Enter')
  const warm = row.getByTestId('reaction-picker').getByRole('button', { name: 'Тепло' })
  await expect(warm).toBeVisible()
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(warm).toHaveCount(0)
  await expect(choose).toBeFocused()
  await page.keyboard.press('Enter')
  await tabTo(page, warm)
  await page.keyboard.press('Enter')
  await expect(row.getByRole('button', { name: 'Тепло' })).toHaveAttribute('aria-pressed', 'true')
  await expect(row.locator(':focus')).toHaveCount(1)

  const reactors = row.getByTestId('post-like-reactors')
  await tabTo(page, reactors)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('dialog').getByRole('listitem').first()).toBeVisible()
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(reactors).toBeFocused()
})

test('ответ на комментарий: форма берёт фокус, отмена и отправка возвращают его', async ({ page }) => {
  await signIn(page)
  await open(page, ownPost)
  const comment = page.getByTestId('comment').first()
  const reply = comment.getByTestId('comment-reply').first()
  await tabTo(page, reply)
  await page.keyboard.press('Enter')
  const field = comment.getByRole('textbox', { name: 'Текст ответа' })
  await expect(field).toBeFocused()
  expect(await axeProblems(page)).toEqual([])
  await tabTo(page, comment.getByTestId('comment-form-cancel'))
  await page.keyboard.press('Enter')
  await expect(field).toHaveCount(0)
  await expect(reply).toBeFocused()

  await page.keyboard.press('Enter')
  await expect(field).toBeFocused()
  await page.keyboard.type('Ответ с клавиатуры')
  await tabTo(page, comment.getByTestId('comment-form-send'))
  await page.keyboard.press('Enter')
  await expect(comment.getByTestId('comment').filter({ hasText: 'Ответ с клавиатуры' })).toBeVisible()
  await expect(reply).toBeFocused()
})

test('ветка комментариев сворачивается и раскрывается, меню комментария закрывается по Escape', async ({
  page,
}) => {
  await signIn(page)
  await open(page, ownPost)
  const collapse = page.getByTestId('comment-collapse').first()
  await tabTo(page, collapse)
  await page.keyboard.press('Enter')
  const expand = page.getByTestId('comment-expand').first()
  await expect(expand).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(collapse).toBeFocused()

  const menu = page.getByTestId('comment-menu').first().getByRole('button').first()
  await tabTo(page, menu)
  await page.keyboard.press('Enter')
  await expect(page.getByRole(isTouch() ? 'dialog' : 'menu')).toBeVisible()
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole(isTouch() ? 'dialog' : 'menu')).toHaveCount(0)
  await expect(menu).toBeFocused()
})

test('подписка и отписка не теряют фокус', async ({ page }) => {
  await signIn(page)
  await open(page, '/u/boris')
  const button = page.getByTestId('subscribe-button')
  await tabTo(page, button)
  const before = (await button.textContent())!
  await page.keyboard.press('Enter')
  await expect(button).not.toHaveText(before)
  await expect(button).toBeFocused()
  // The next press counts once the server has answered.
  await expect(button).not.toHaveAttribute('aria-disabled', 'true')
  await page.keyboard.press('Enter')
  await expect(button).toHaveText(before)
  await expect(button).toBeFocused()
})

test('просмотр фото держит фокус и возвращает его', async ({ page }) => {
  await open(page, photos)
  const photo = page.getByTestId('post-gallery-open').nth(1)
  await tabTo(page, photo)
  await page.keyboard.press('Enter')
  await expectTrapped(page, 'Просмотр фото')
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(photo).toBeFocused()
})

test('пост пишется с клавиатуры: меню блоков, перестановка, выход из текста к «Опубликовать»', async ({
  page,
}) => {
  await signIn(page)
  await open(page, '/write')
  const editor = page.getByTestId('editor-window')
  const blocks = editor.locator('.ce-block')
  await expect(blocks).toHaveCount(1)
  await tabTo(page, page.getByTestId('editor-title'))
  await page.keyboard.type('Пост без мыши')
  await page.keyboard.press('Tab')
  await page.keyboard.type('Первый')
  await expect(blocks.first()).toContainText('Первый')
  await page.keyboard.press('Enter')
  // «/» opens the menu in an empty block: the new one must have the caret.
  await expect(blocks.nth(1).locator('[contenteditable]')).toBeFocused()
  await page.keyboard.press('/')
  const menu = editor.locator('.ce-toolbox .ce-popover--opened > .ce-popover__container')
  await expect(menu).toBeVisible()
  expect(await axeProblems(page)).toEqual([])
  const search = menu.getByRole('combobox', { name: 'Поиск' })
  // The phone's sheet leaves the caret in the text until its search is asked for.
  if (isTouch()) await tabTo(page, search)
  await expect(search).toBeFocused()
  await page.keyboard.type('цит')
  await expect(menu.getByRole('option')).toHaveText(['Цитата'])
  if (!isTouch()) {
    await page.keyboard.press('ArrowDown')
    const option = menu.getByRole('option', { name: 'Цитата', selected: true })
    await expect(search).toHaveAttribute('aria-activedescendant', (await option.getAttribute('id'))!)
  }
  await page.keyboard.press('Enter')
  await expect(menu).toHaveCount(0)
  await page.keyboard.type('Второй')
  await page.keyboard.press('ControlOrMeta+Shift+ArrowUp')
  await expect(blocks.first()).toContainText('Второй')

  await page.keyboard.press('ControlOrMeta+/')
  await expectTrapped(page, 'Горячие клавиши')
  expect(await axeProblems(page)).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog', { name: 'Горячие клавиши' })).toHaveCount(0)
  await expect(editor.locator('.ce-block :focus')).toHaveCount(1)

  await tabTo(page, editor.getByRole('button', { name: 'Опубликовать' }))
})

test('сообщение уходит по Enter, фокус остаётся в поле', async ({ page }) => {
  await signIn(page)
  await open(page, dialog)
  const field = page.getByTestId('dialog-composer').getByRole('textbox')
  await tabTo(page, field)
  await page.keyboard.type('Привет с клавиатуры')
  await tabTo(page, page.getByTestId('dialog-composer').getByRole('button', { name: 'Отправить' }))
  await page.keyboard.press('Enter')
  await expect(page.getByTestId('dialog-message-text').last()).toHaveText('Привет с клавиатуры')
  await expect(field).toBeFocused()
})
