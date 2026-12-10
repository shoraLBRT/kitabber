import type { APIRequestContext, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// An edit of a channel's post offered to its author (E19-11b, FR-TG-4, ADR-0254) in both profiles against the fake API
// (e2e/fake-api.mjs): POST /__telegram-edit makes a published post of the signed-in person's channel that they already
// edited here, offers the channel's edit of it and puts its row from «Telegram» on top of the notifications, as the relay
// and the workers host would. «Показать правку канала» shows the channel's text, «Применить» makes it the post's text,
// «Оставить свой текст» keeps the author's, and the antispam's refusal stays under the buttons. When an edit is offered
// and what applying it changes in the relay is the backend's and is tested there (TelegramRelayWorkersTests,
// TelegramEditApiTests, NotificationGenerationTests).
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

async function offer(request: APIRequestContext, address: string, spam = false): Promise<string> {
  const response = await request.post(`${api}/__telegram-edit`, {
    headers: { 'x-forwarded-for': address },
    data: { spam },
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

test.describe('правка поста канала, предложенная автору', () => {
  test('правку канала видно в уведомлении, «Применить» делает её текстом поста', async ({
    page,
    request,
  }) => {
    const address = newAddress()
    await signIn(page, address)
    const post = await offer(request, address)

    const list = await openNotifications(page)
    const edit = list.getByTestId('telegram-edit')
    await expect(list.getByTestId('notification').first()).toContainText('Telegram пост изменён в канале')

    await press(edit.getByRole('button', { name: 'Показать правку канала' }))
    await expect(edit.getByTestId('telegram-edit-text')).toContainText('Канал: черенкуем в августе.')
    await expectNoHorizontalScroll(page)

    await press(edit.getByRole('button', { name: 'Применить' }))
    await expect(page.getByText('Правка канала применена')).toBeVisible()
    await expect(page.getByTestId('telegram-edit')).toHaveCount(0)

    await page.goto(`/u/-/${post}`)
    await expect(page.getByText('Канал: черенкуем в августе.')).toBeVisible()

    // An answered edit does not come back.
    await page.goto('/notifications')
    await waitForHydration(page)
    await expect(page.getByTestId('telegram-edit')).toHaveCount(0)
  })

  test.describe(() => {
    // The antispam refuses the request on purpose (fake-api.mjs gives such a post an id ending in a42200000422).
    test.use({ missingResources: ['a42200000422'] })

    test('«Оставить свой текст» сохраняет текст автора, отказ антиспама остаётся под кнопками', async ({
      page,
      request,
    }) => {
      const address = newAddress()
      await signIn(page, address)
      const post = await offer(request, address, true)

      const list = await openNotifications(page)
      const edit = list.getByTestId('telegram-edit')
      await press(edit.getByRole('button', { name: 'Применить' }))
      await expect(edit.getByRole('alert')).toHaveText('Пост похож на рекламу, опубликовать его нельзя.')
      await expect(edit).toHaveCount(1)

      await press(edit.getByRole('button', { name: 'Оставить свой текст' }))
      await expect(page.getByText('Ваш текст оставлен')).toBeVisible()
      await expect(page.getByTestId('telegram-edit')).toHaveCount(0)

      await page.goto(`/u/-/${post}`)
      await expect(page.getByText('Свой текст автора о смородине.')).toBeVisible()
    })
  })
})
