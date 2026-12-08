import { randomUUID } from 'node:crypto'
import type { APIRequestContext, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// «онлайн» (E04-09, #213, FR-PROFILE, ADR-0231) in both profiles against the fake API: the status comes to the open page
// of a blog over the realtime channel and goes the same way; a guest has none; the choice in the blog settings is saved.
// Who may see whom is decided by the server and tested there (PresenceApiTests, PresenceIntegrationTests).

const api = 'http://127.0.0.1:3102'
const boris = '0195f3a0-0000-7000-8000-000000000002'
const topic = `presence:${boris}`

async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = randomUUID()
  await page.setExtraHTTPHeaders({
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    'x-e2e-client': client,
  })
  return client
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function watches(request: APIRequestContext, client: string): Promise<boolean> {
  const state = await (await request.get(`${api}/__realtime?client=${client}`)).json()
  return (state.connections as { open: boolean; topics: string[] }[]).some(
    (c) => c.open && c.topics.includes(topic),
  )
}

const push = (request: APIRequestContext, client: string, online: boolean) =>
  request.post(`${api}/__realtime/push?client=${client}`, {
    data: { topic, type: 'presence.changed', data: { online } },
  })

test.describe('статус «онлайн»', () => {
  test('появляется и пропадает на открытой странице блога по каналу', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await signIn(page)
    await page.goto('/u/boris')
    await waitForHydration(page)
    const status = page.getByTestId('blog-online')
    await expect.poll(() => watches(request, client)).toBe(true)
    await expect(status).toHaveCount(0)

    await push(request, client, true)
    await expect(status).toHaveText('онлайн')
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Борис')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await push(request, client, false)
    await expect(status).toHaveCount(0)

    // A break of the channel: the page watches again and takes the status the hub answers with.
    await push(request, client, true)
    await expect(status).toBeVisible()
    await request.post(`${api}/__realtime/drop?client=${client}`)
    await expect(status).toHaveCount(0)
    await expect.poll(() => watches(request, client)).toBe(true)
  })

  test('гость статуса не видит и за ним не следит', async ({ page, request }) => {
    const client = await asOwnClient(page)
    await page.goto('/u/boris')
    await waitForHydration(page)
    await expect(page.getByTestId('blog')).toBeVisible()
    await expect(page.getByTestId('blog-online')).toHaveCount(0)
    expect(await watches(request, client)).toBe(false)
  })

  test('владелец скрывает свой статус в настройках блога, и выбор сохраняется', async ({ page }) => {
    await asOwnClient(page)
    await signIn(page)
    await page.goto('/settings/blog')
    await waitForHydration(page)
    const choice = page.getByRole('checkbox', { name: 'Показывать, когда я онлайн' })
    await expect(choice).toBeChecked()
    await expect(choice).toHaveAccessibleDescription(/вы тоже не увидите, кто сейчас онлайн/)
    const saved = page.waitForResponse(
      (response) => response.url().endsWith('/bff/blog-presence') && response.request().method() === 'PUT',
    )
    await choice.focus()
    await page.keyboard.press('Space')
    expect((await saved).ok()).toBe(true)
    await expect(page.getByText('Изменения сохранены')).toBeVisible()
    await expectNoHorizontalScroll(page)

    await page.reload()
    await waitForHydration(page)
    await expect(choice).not.toBeChecked()
  })
})
