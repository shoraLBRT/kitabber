import type { APIRequestContext } from '@playwright/test'
import { expect, expectNoHorizontalScroll, test } from './fixtures'

// The moderation warning over a post (E15-06, FR-MOD, ADR-0198) in both profiles against the fake API
// (e2e/fake-api.mjs), which warns a post for one client address (POST /__warning?client=) as a moderator would in the
// admin panel: the card in «Свежем» and the post page show «Предупреждение от модерации» with the explanation above the
// post, and both lose it once the warning is taken off. Who may warn, the text's limits and the journal are the
// backend's (WarningApiTests); the moderators' section is the admin's e2e.
const api = 'http://127.0.0.1:3102'
const text = 'Факты в посте не подтверждены источниками.'

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function warn(request: APIRequestContext, client: string, postId: string, warning: string | null) {
  const response = await request.post(`${api}/__warning?client=${client}`, {
    data: { postId, text: warning },
  })
  expect(response.status()).toBe(204)
}

test('предупреждение от модерации видно в карточке и на странице поста, пока его не снимут', async ({
  page,
  request,
}) => {
  const client = newClient()
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
  await page.goto('/new')
  const first = page.getByTestId('feed-card').first()
  await expect(first).toBeVisible()
  await expect(page.getByTestId('moderation-warning')).toHaveCount(0)
  const href = (await first.getByTestId('feed-card-title').getAttribute('href')) ?? ''
  const postId = /([0-9a-f-]{36})/.exec(href)?.[1] ?? ''
  expect(postId).not.toBe('')

  await warn(request, client, postId, text)
  await page.reload()
  const warning = first.getByTestId('moderation-warning')
  await expect(warning).toContainText('Предупреждение от модерации')
  await expect(warning.getByTestId('moderation-warning-text')).toHaveText(text)
  await expect(page.getByTestId('moderation-warning')).toHaveCount(1)
  await expectNoHorizontalScroll(page)

  await page.goto(href)
  const onPage = page.getByTestId('post').getByTestId('moderation-warning')
  await expect(onPage.getByTestId('moderation-warning-text')).toHaveText(text)
  await expectNoHorizontalScroll(page)

  await warn(request, client, postId, null)
  await page.reload()
  await expect(page.getByTestId('post')).toBeVisible()
  await expect(page.getByTestId('moderation-warning')).toHaveCount(0)
})
