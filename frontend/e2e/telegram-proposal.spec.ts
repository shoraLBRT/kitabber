import type { APIRequestContext, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// A proposal of a channel's post (E19-10, FR-TG-4, ADR-0243) in both profiles against the fake API (e2e/fake-api.mjs):
// POST /__telegram-proposal makes a new post of the signed-in person's channel their draft and puts its row from
// «Telegram» on top of the notifications, as the relay and the workers host would. «Опубликовать» publishes it in one
// press, «Пропустить» deletes it and it does not come back after a reload, «Править» opens the editor with its blocks.
// Which posts become proposals and what the answers change in the relay is the backend's and is tested there
// (TelegramRelayWorkersTests, TelegramProposalApiTests, NotificationGenerationTests).
const api = 'http://127.0.0.1:3102'

function newAddress(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page, address: string): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

async function propose(request: APIRequestContext, address: string): Promise<string> {
  const response = await request.post(`${api}/__telegram-proposal`, {
    headers: { 'x-forwarded-for': address },
  })
  expect(response.status()).toBe(201)
  return ((await response.json()) as { postId: string }).postId
}

async function openNotifications(page: Page) {
  await page.goto('/notifications')
  await waitForHydration(page)
  const list = page.getByTestId('notifications-page').getByTestId('notification-list')
  await expect(list.getByTestId('notification').first()).toBeVisible()
  return list
}

test.use({ actionTimeout: 10_000 })

test.describe('предложение переноса поста из Telegram', () => {
  test('«Опубликовать» публикует пост одним нажатием, «Пропустить» убирает предложение навсегда', async ({
    page,
    request,
  }) => {
    const address = newAddress()
    await signIn(page, address)
    await propose(request, address)
    await propose(request, address)

    const list = await openNotifications(page)
    const proposals = list.getByTestId('telegram-proposal')
    await expect(proposals).toHaveCount(2)
    await expect(list.getByTestId('notification').first()).toContainText('Telegram в вашем канале новый пост')
    await expectNoHorizontalScroll(page)

    await press(proposals.first().getByRole('button', { name: 'Опубликовать' }))
    await expect(page.getByText('Пост опубликован')).toBeVisible()
    await expect(proposals).toHaveCount(1)

    await press(proposals.first().getByRole('button', { name: 'Пропустить' }))
    await expect(page.getByText('Пост пропущен, он не вернётся')).toBeVisible()
    await expect(proposals).toHaveCount(0)

    // Answered proposals do not come back.
    await openNotifications(page)
    await expect(page.getByTestId('telegram-proposal')).toHaveCount(0)
  })

  test('«Править» открывает редактор с блоками поста', async ({ page, request }) => {
    const address = newAddress()
    await signIn(page, address)
    const draft = await propose(request, address)

    const list = await openNotifications(page)
    await press(list.getByTestId('telegram-proposal').getByRole('link', { name: 'Править' }))

    await page.waitForURL((url) => url.pathname === '/write' && url.searchParams.get('draft') === draft)
    await expect(page.getByText('Черенкуем смородину.')).toBeVisible()
  })
})
