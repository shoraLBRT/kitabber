import { expect, isTouch, press, test, waitForHydration } from './fixtures'
import type { Page } from '@playwright/test'

// The tools of a topic's owner and moderators (E11-09, FR-TOPIC, ADR-0186) in both profiles against the fake API
// (e2e/fake-api.mjs), which keeps the topics, the pins and the removals per client address: Анна accepts the topic
// «Книги» of Борис, then pins his post at the top of the topic from its «…» menu, takes the pin off and removes the post
// from the topic with a reason, and the post moves to Борис's blog. A reader who does not run the topic sees none of
// it. That the server refuses them in another topic and journals every action is tested by the backend
// (TopicModerationApiTests); the menu's items and the dialog by tests/post/PostMenu.spec.ts and TopicRemoveDialog.spec.ts.
const books = '0195f3a0-0000-7000-8000-0000000000b4'
const borisPost = '/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni'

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

test.use({ actionTimeout: 10_000 })

test('владелец темы закрепляет пост в теме и убирает его из темы с причиной', async ({ page }) => {
  await asOwnClient(page)
  await signIn(page)
  await page.goto(borisPost)
  await waitForHydration(page)
  const before = await openMenu(page)
  await expect(before.first()).toBeVisible()
  await expect(before.filter({ hasText: 'в теме' })).toHaveCount(0)
  await page.keyboard.press('Escape')

  await page.goto(`/topics/${books}/manage`)
  await waitForHydration(page)
  await press(page.getByTestId('transfer-accept'))
  await expect(page.getByText('Теперь тема ваша')).toBeVisible()

  await page.goto(borisPost)
  await waitForHydration(page)
  const items = await openMenu(page)
  await expect(items.filter({ hasText: 'Закрепить в теме' })).toHaveCount(1)
  await press(items.filter({ hasText: 'Закрепить в теме' }))
  await expect(page.getByText('Пост закреплён в теме')).toBeVisible()

  const pinned = await openMenu(page)
  await expect(pinned.filter({ hasText: 'Открепить в теме' })).toHaveCount(1)
  await press(pinned.filter({ hasText: 'Убрать из темы' }))
  const dialog = page.getByTestId('topic-remove-dialog')
  await expect(dialog).toBeVisible()
  await press(page.getByTestId('topic-remove-confirm'))
  await expect(dialog.getByText('Выберите причину.')).toBeVisible()
  await page.getByTestId('topic-remove-reason').selectOption('other')
  await press(page.getByTestId('topic-remove-confirm'))
  await expect(dialog.getByText('С причиной «Другое» напишите, в чём дело.')).toBeVisible()
  await dialog.getByRole('textbox', { name: 'Слова автору' }).fill('Не про книги')
  await press(page.getByTestId('topic-remove-confirm'))
  await expect(page.getByText('Пост убран из темы')).toBeVisible()
  await page.waitForURL((url) => url.pathname.startsWith('/u/boris/'))
})
