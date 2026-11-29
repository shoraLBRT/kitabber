import type { APIRequestContext, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The section «Подписки» (E11-05, FR-SUB, ADR-0130) in both profiles against the fake API (e2e/fake-api.mjs, which
// keeps the person's subscriptions per client address): the person's own blogs and topics newest first, the search by
// name, the kinds «Блоги» / «Темы», «Отписаться» from several in one action; the states «загрузка», «пусто», «ошибка»;
// a guest is asked to sign in. The rules (only one's own, idempotent, at most 100) are tested by the backend
// (OwnSubscriptionApiTests); the list's states one by one in tests/subscriptions/OwnSubscriptionList.spec.ts.
const fakeApi = 'http://127.0.0.1:3102'
const owner = '0195f3a0-0000-7000-8000-000000000001'
const token = `e30.${Buffer.from(JSON.stringify({ sub: owner })).toString('base64url')}.e30`
const boris = '0195f3a0-0000-7000-8000-0000000000b2'
const books = '0195f3a0-0000-7000-8000-0000000000b4'
const science = '0195f3a0-0000-7000-8000-0000000000b5'

async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  return client
}

// The subscriptions are made straight in the fake API, one after another, so «Наука» is the newest.
async function follow(request: APIRequestContext, client: string, ...blogIds: string[]): Promise<void> {
  for (const id of blogIds) {
    const response = await request.put(`${fakeApi}/api/v1/blogs/${id}/subscription`, {
      headers: { 'x-forwarded-for': client, authorization: `Bearer ${token}` },
    })
    expect(response.status()).toBe(200)
  }
}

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
    await press(page.getByTestId('menu-screen').getByRole('link', { name: 'Подписки' }))
    await page.waitForURL((url) => url.pathname === '/subscriptions')
  } else {
    await page.goto('/subscriptions')
    await waitForHydration(page)
  }
  return page.getByTestId('subscriptions')
}

const names = (section: ReturnType<Page['getByTestId']>) => section.getByTestId('own-subscription-name')

test.use({ actionTimeout: 10_000 })

test.describe('раздел «Подписки»', () => {
  test('свои подписки ищутся, фильтруются и отписываются по несколько за раз', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await follow(request, client, boris, books, science)
    await signIn(page)
    const section = await openSection(page)

    await expect(names(section)).toHaveText(['Наука', 'Книги', 'Борис'])
    await section.getByTestId('own-subscriptions-search').fill('кни')
    await expect(names(section)).toHaveText(['Книги'])
    await section.getByTestId('own-subscriptions-search').fill('')
    await press(section.getByTestId('own-subscriptions-kind-topic'))
    await expect(names(section)).toHaveText(['Наука', 'Книги'])
    await press(section.getByTestId('own-subscriptions-kind-all'))
    await expect(names(section)).toHaveText(['Наука', 'Книги', 'Борис'])

    await section.getByRole('checkbox', { name: 'Выбрать: Книги' }).check()
    await section.getByRole('checkbox', { name: 'Выбрать: Борис' }).check()
    const button = section.getByTestId('own-subscriptions-unsubscribe')
    await expect(button).toHaveText('Отписаться (2)')
    const done = page.waitForResponse(
      (response) => new URL(response.url()).pathname === '/bff/unsubscribe-many',
    )
    await press(button)
    expect((await done).ok()).toBe(true)

    await expect(names(section)).toHaveText(['Наука'])
    await expect(page.getByText('Вы отписались от 2 подписок')).toBeVisible()
    await expect(button).toHaveText('Отписаться')
    const left = await request.get(`${fakeApi}/api/v1/subscriptions`, {
      headers: { 'x-forwarded-for': client, authorization: `Bearer ${token}` },
    })
    expect((await left.json()).items.map((card: { id: string }) => card.id)).toEqual([science])
    await expectNoHorizontalScroll(page)
  })

  test('«Выбрать все» отписывает от всех показанных, и список пустеет', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await follow(request, client, books, science)
    await signIn(page)
    const section = await openSection(page)

    await expect(names(section)).toHaveCount(2)
    await section.getByTestId('own-subscriptions-select-all').check()
    await expect(section.getByTestId('own-subscriptions-unsubscribe')).toHaveText('Отписаться (2)')
    await press(section.getByTestId('own-subscriptions-unsubscribe'))
    await expect(section.getByTestId('own-subscriptions-empty')).toHaveText(
      'Вы пока ни на кого не подписаны.',
    )
  })

  test('пока список загружается, видны заглушки', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await follow(request, client, books)
    await signIn(page)
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/own-subscriptions**', async (route) => {
      await held
      await route.continue()
    })
    const section = await openSection(page)
    await expect(section.getByTestId('own-subscriptions-loading')).toBeVisible()
    release()
    await expect(names(section)).toHaveText(['Книги'])
  })

  test('гостю раздел предлагает войти', async ({ page }) => {
    await asOwnClient(page)
    await page.goto('/subscriptions')
    await waitForHydration(page)
    await expect(page.getByTestId('subscriptions-guest')).toContainText(
      'Войдите, чтобы видеть свои подписки.',
    )
    await expect(page.getByTestId('own-subscriptions')).toHaveCount(0)
  })
})

test.describe('раздел «Подписки»: сбой', () => {
  // The browser logs the failed request of the list; that one is expected here.
  test.use({ missingResources: ['/bff/own-subscriptions?type=personal'] })

  test('без подписок — пустое состояние, а сбой — ошибка с «Повторить»', async ({ page }) => {
    await asOwnClient(page)
    await signIn(page)
    const section = await openSection(page)
    await expect(section.getByTestId('own-subscriptions-empty')).toHaveText(
      'Вы пока ни на кого не подписаны.',
    )

    await page.route('**/bff/own-subscriptions**', (route) => route.fulfill({ status: 502, body: '{}' }))
    await press(section.getByTestId('own-subscriptions-kind-personal'))
    await expect(section).toContainText('Не удалось загрузить подписки.')
    await page.unroute('**/bff/own-subscriptions**')
    await press(section.getByTestId('own-subscriptions-retry'))
    await expect(section.getByTestId('own-subscriptions-empty')).toHaveText(
      'Вы не подписаны ни на один блог.',
    )
  })
})
