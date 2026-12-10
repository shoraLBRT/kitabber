import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The announcement of a post in the author's Telegram channel (E19-19, FR-TG-8, ADR-0257) in both profiles against the
// fake API and its fake gateway: the author links a channel and turns its announcements on in /settings/telegram, writes
// a post, and announces it with one action from the post's «…» menu; the channel shows «Отправляется», then the sent
// announcement with its link. What the API decides is tested there (TelegramAnnouncementApiTests,
// TelegramAnnouncementWorkersTests).

const api = 'http://127.0.0.1:3102'

/** A toast on the screen trips axe in the toaster itself (#658); the checks wait until it is gone. */
const noToasts = (page: Page) =>
  expect(page.getByTestId('toasts-polite').locator('li')).toHaveCount(0, { timeout: 10_000 })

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

test.setTimeout(90_000)

test('автор анонсирует свой пост в канале одним действием', async ({ page, request }) => {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const address = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address })
  await signIn(page)

  // The channel, with its announcements on.
  await page.goto('/settings/telegram')
  await waitForHydration(page)
  const wizard = page.getByTestId('telegram-channels')
  await press(wizard.getByRole('button', { name: 'Привязать канал' }))
  await expect(wizard.getByTestId('telegram-code')).toBeVisible()
  const seen = await request.post(`${api}/__telegram/seen?client=${address}`, {
    data: { channel: '-1002400', title: 'Сад и огород', url: 'https://t.me/sad_ogorod' },
  })
  expect(seen.status()).toBe(204)
  await press(wizard.getByRole('button', { name: 'Да, это мой канал' }))
  await expect(page.getByTestId('channel-import-choose')).toBeVisible()
  await page.goto('/settings/telegram')
  await waitForHydration(page)
  const announcements = page
    .getByTestId('telegram-channel')
    .getByRole('checkbox', { name: 'Анонсы постов в канале' })
  await expect(announcements).not.toBeChecked()
  await press(announcements)
  await expect(page.getByTestId('toasts-polite')).toContainText('Анонсы в канале включены')

  // The post.
  await page.goto('/write')
  await waitForHydration(page)
  await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
  await press(page.locator('.ce-paragraph').first())
  await page.keyboard.type('Поливаем вечером, под корень.')
  await press(page.getByTestId('editor-publish'))
  await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
  await waitForHydration(page)

  // One action from the menu.
  await press((await openMenu(page)).filter({ hasText: 'Анонсировать в Telegram' }))
  const dialog = page.getByRole('dialog', { name: 'Анонс в Telegram' })
  const channel = dialog.getByTestId('telegram-announce-channel')
  await expect(channel).toContainText('t.me/sad_ogorod')
  await expect(channel).toContainText('Ещё не анонсирован')
  await expectNoHorizontalScroll(page)
  await noToasts(page)
  expect(await axeProblems(page), 'axe').toEqual([])
  await press(dialog.getByRole('button', { name: 'Анонсировать' }))
  await expect(page.getByTestId('toasts-polite')).toContainText('Анонс отправлен')
  await expect(channel).toContainText('Отправляется')
  await expect(dialog.getByRole('button', { name: 'Анонсировать' })).toHaveCount(0)
  await press(dialog.getByRole('button', { name: 'Закрыть' }).last())
  await expect(dialog).toBeHidden()

  // The gateway answered: the announcement is in the channel.
  await press((await openMenu(page)).filter({ hasText: 'Анонсировать в Telegram' }))
  await expect(channel).toContainText('Анонсирован')
  await expect(dialog.getByRole('link', { name: 'Открыть анонс' })).toHaveAttribute(
    'href',
    'https://t.me/sad_ogorod/100000',
  )
  await noToasts(page)
  expect(await axeProblems(page), 'axe').toEqual([])
})
