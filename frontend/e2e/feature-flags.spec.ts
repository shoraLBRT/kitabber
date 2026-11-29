import type { APIRequestContext, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The flags of features (E01-14, ADR-0125) in both profiles against the fake API (e2e/fake-api.mjs): the page gets
// the flags when it loads, and a flag switched on the API shows on the next load, with no new build of the site. The
// test sets its flags explicitly, for its own client address only (POST /__feature-flags?client=), so the other
// tests keep every flag off. The reading rules are in tests/feature-flags.spec.ts.

const api = 'http://127.0.0.1:3102'
const annas = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function setFlags(
  request: APIRequestContext,
  client: string,
  flags: Record<string, boolean>,
): Promise<void> {
  const response = await request.post(`${api}/__feature-flags?client=${client}`, { data: flags })
  expect(response.ok()).toBe(true)
}

async function menuItems(page: Page) {
  await page.goto(annas)
  await waitForHydration(page)
  await press(page.getByTestId('post-header').getByRole('button', { name: 'Меню поста' }))
  return isTouch()
    ? page.getByRole('dialog', { name: 'Меню поста' }).getByTestId('post-menu-sheet').getByRole('button')
    : page.getByRole('menu', { name: 'Меню поста' }).getByRole('menuitem')
}

test.use({ actionTimeout: 10_000 })

test('флаг, переключённый на API, меняет меню поста при следующей загрузке', async ({ page, request }) => {
  const client = newClient()
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })

  await setFlags(request, client, { postReport: true })
  await expect(await menuItems(page)).toHaveText(['Ответить постом', 'Пожаловаться', 'Скопировать ссылку'])

  await setFlags(request, client, { postReport: false })
  await expect(await menuItems(page)).toHaveText(['Ответить постом', 'Скопировать ссылку'])
})
