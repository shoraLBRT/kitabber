import type { Browser, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The co-author of a post (E07-13, FR-POST, ADR-0232) in both profiles against the fake API (e2e/fake-api.mjs): Anna
// invites Boris from the «…» menu, first with a nickname nobody has and through a failure; until he accepts, a guest sees
// nothing of it. Boris accepts above the post: his name stands in the header and the post is in both blogs. He edits the
// text, which Anna sees in the history as his; then he leaves. Anna and Boris are two browsers of one client address, as
// the fake keeps the feeds by it. The rights are tested by the backend (CoAuthorApiTests).
const borisAccount = '0195f3a0-0000-7000-8000-000000000002'

function clientAddress(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function newReader(browser: Browser, baseURL: string, headers: Record<string, string>): Promise<Page> {
  const viewport = test.info().project.use.viewport
  const context = await browser.newContext({
    baseURL,
    viewport,
    hasTouch: isTouch(),
    isMobile: test.info().project.use.isMobile,
    extraHTTPHeaders: headers,
  })
  return context.newPage()
}

async function openMenu(page: Page) {
  await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
  return isTouch()
    ? page.getByRole('dialog', { name: 'Меню поста' }).getByTestId('post-menu-sheet').getByRole('button')
    : page.getByRole('menu', { name: 'Меню поста' }).getByRole('menuitem')
}

async function open(page: Page, path: string): Promise<void> {
  await page.goto(path)
  await waitForHydration(page)
}

async function append(page: Page, text: string): Promise<void> {
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.press('End')
  await page.keyboard.type(text)
}

// The refused nickname and the failure are what the test asks for: the browser logs both answers.
test.use({ actionTimeout: 10_000, missingResources: ['/bff/co-author'] })
test.setTimeout(90_000)

test('соавтор принимает приглашение, пост виден в двух блогах, соавтор правит текст и выходит', async ({
  page,
  browser,
  baseURL,
}) => {
  const address = { 'x-forwarded-for': clientAddress() }
  await page.setExtraHTTPHeaders(address)
  await signIn(page)
  await open(page, '/write')
  await append(page, 'Пост двух авторов.')
  await press(page.getByTestId('editor-publish'))
  await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
  const path = new URL(page.url()).pathname
  await waitForHydration(page)

  // The invitation: a nickname nobody has, a failure of the server, then Boris.
  await press((await openMenu(page)).filter({ hasText: 'Соавтор' }))
  const dialog = page.getByRole('dialog', { name: 'Соавтор' })
  const nickname = dialog.getByLabel('Никнейм')
  await expect(nickname).toBeFocused()
  await nickname.fill('nobody')
  await page.keyboard.press('Enter')
  await expect(dialog).toContainText('Человека с таким адресом нет.')
  await expect(nickname).toHaveAttribute('aria-invalid', 'true')
  expect(await axeProblems(page), 'axe').toEqual([])
  await expectNoHorizontalScroll(page)
  await nickname.fill('outage')
  await press(dialog.getByRole('button', { name: 'Пригласить' }))
  await expect(dialog.getByRole('alert')).toHaveText('Не получилось. Попробуйте ещё раз.')
  await nickname.fill('@boris')
  await press(dialog.getByRole('button', { name: 'Пригласить' }))
  await expect(page.getByText('Приглашение отправлено')).toBeVisible()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('button', { name: 'Меню поста' }).first()).toBeFocused()
  await expect(page.getByTestId('post-co-author')).toHaveCount(0)

  // Nobody else sees it.
  const guest = await newReader(browser, baseURL!, address)
  await open(guest, path)
  await expect(guest.getByTestId('post-blocks')).toContainText('Пост двух авторов.')
  await expect(guest.getByTestId('co-author-invitation')).toHaveCount(0)
  await expect(guest.getByTestId('post-co-author')).toHaveCount(0)

  // Boris accepts above the post.
  const boris = await newReader(browser, baseURL!, { ...address, 'x-fake-account': borisAccount })
  await signIn(boris)
  await open(boris, path)
  const invitation = boris.getByTestId('co-author-invitation')
  await expect(invitation).toContainText('приглашает вас в соавторы')
  expect(await axeProblems(boris), 'axe').toEqual([])
  await expectNoHorizontalScroll(boris)
  await press(invitation.getByRole('button', { name: 'Принять' }))
  await expect(invitation).toBeHidden()
  await expect(boris.getByTestId('post-co-author')).toContainText('Борис')
  await expect(boris.getByTestId('post')).toBeFocused()
  await expectNoHorizontalScroll(boris)

  // The post is in both blogs with both names, at the author's address.
  for (const blog of ['anna', 'boris']) {
    await open(guest, `/u/${blog}`)
    const card = guest.getByTestId('feed-card').filter({ hasText: 'Пост двух авторов.' })
    await expect(card).toHaveCount(1)
    await expect(card.getByTestId('feed-card-author')).toContainText('Анна')
    await expect(card.getByTestId('feed-card-co-author')).toHaveAttribute('href', '/u/boris')
    await expect(card.getByTestId('feed-card-date')).toHaveAttribute('href', path)
    await expectNoHorizontalScroll(guest)
  }

  // Boris edits the text; the settings of the post stay the author's, and so do its other tools.
  const items = await openMenu(boris)
  await expect(items.filter({ hasText: /История версий|Удалить|Снять с публикации/ })).toHaveCount(0)
  await press(items.filter({ hasText: 'Редактировать' }))
  await boris.waitForURL((url) => url.pathname === '/write')
  await waitForHydration(boris)
  await append(boris, ' Правка Бориса.')
  await expect(boris.getByTestId('editor-settings')).toHaveCount(0)
  await press(boris.getByTestId('editor-publish'))
  await boris.waitForURL((url) => url.pathname === path)
  await expect(boris.getByTestId('post-blocks')).toContainText('Пост двух авторов. Правка Бориса.')

  // Anna sees whose edit it was.
  await open(page, path)
  await expect(page.getByTestId('post-blocks')).toContainText('Правка Бориса.')
  await press((await openMenu(page)).filter({ hasText: 'История версий' }))
  await expect(page.getByTestId('post-version').first()).toContainText('соавтор: Борис')
  await expect(page.getByTestId('post-version').last()).not.toContainText('соавтор')
  await page.keyboard.press('Escape')

  // Boris leaves: the post stays Anna's alone.
  await waitForHydration(boris)
  await press((await openMenu(boris)).filter({ hasText: 'Соавтор' }))
  await press(
    boris.getByRole('dialog', { name: 'Соавтор' }).getByRole('button', { name: 'Выйти из соавторов' }),
  )
  await expect(boris.getByTestId('post-co-author')).toHaveCount(0)
  await expect(boris.getByRole('button', { name: 'Меню поста' }).first()).toBeFocused()
  await open(guest, '/u/boris')
  await expect(guest.getByTestId('feed-card').filter({ hasText: 'Пост двух авторов.' })).toHaveCount(0)
  await boris.context().close()
  await guest.context().close()
})
