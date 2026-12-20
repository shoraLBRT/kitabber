import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// «Читайте также» under a post (E07-12, FR-POST, ADR-0211) in both profiles against the fake API (e2e/fake-api.mjs: six
// of seven posts the client has not opened). Which posts are close, and that hidden topics, blocked authors and what
// moderation removed never come, is the backend's (RecommendationRulesTests, PostRecommendationApiTests). axe and the
// walk with Tab over the block are in e2e/accessibility.spec.ts.

const id = '0195f3a0-0000-7000-8000-0000000002c0'
const path = `/u/boris/${id}`
const request = `/bff/recommendations?postId=${id}`

async function signIn(page: Page): Promise<void> {
  // A client of its own: the fake API keeps the opened posts per address.
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

async function openBlock(page: Page) {
  await page.goto(path)
  await waitForHydration(page)
  const block = page.getByTestId('recommendations')
  await block.scrollIntoViewIfNeeded()
  return block
}

const titles = (...numbers: number[]) => numbers.map((n) => `Рекомендация ${n}`)

test.describe('«Читайте также»', () => {
  test('под постом шесть карточек; открытый пост уступает место следующему', async ({ page }) => {
    await signIn(page)
    let block = await openBlock(page)
    await expect(block.getByRole('heading', { level: 2, name: 'Читайте также' })).toBeVisible()
    const title = block.getByTestId('embedded-post-title')
    await expect(title).toHaveText(titles(1, 2, 3, 4, 5, 6))
    await expectNoHorizontalScroll(page)
    // Two columns on a desktop, one on a phone. Both cards are measured in one call: «Репосты» and «Ответы» above the
    // block may still be loading and then move it, so two calls could see two layouts (#614).
    const tops = await block
      .getByTestId('recommendation')
      .evaluateAll((cards) => cards.map((card) => card.getBoundingClientRect().y))
    expect(tops).toHaveLength(6)
    if (isTouch()) expect(tops[1]).toBeGreaterThan(tops[0]!)
    else expect(tops[1]).toBe(tops[0])

    const opened = page.waitForResponse(
      (response) => response.url().endsWith('/bff/views') && response.request().method() === 'POST',
    )
    await press(title.nth(1))
    await page.waitForURL((url) => url.pathname.endsWith('2c2'))
    await expect(page.getByTestId('post')).toContainText('Рекомендация 2')
    await opened

    block = await openBlock(page)
    await expect(block.getByTestId('embedded-post-title')).toHaveText(titles(1, 3, 4, 5, 6, 7))
  })

  test('гостю блок тоже показан', async ({ page }) => {
    const block = await openBlock(page)
    await expect(block.getByTestId('recommendation')).toHaveCount(6)
  })

  test('без рекомендаций блока нет', async ({ page }) => {
    await page.goto('/u/anna/0195f3a0-0000-7000-8000-0000000000d0')
    await waitForHydration(page)
    await page.getByTestId('replies').scrollIntoViewIfNeeded()
    await expect(page.getByTestId('recommendations')).toHaveCount(0)
    await expect(page.getByTestId('post')).toBeVisible()
  })

  test.describe('сбой', () => {
    // The browser logs the answer 502 of the block's request.
    test.use({ missingResources: [request] })

    test('загрузка и ошибка не трогают пост, «Повторить» показывает карточки', async ({ page }) => {
      let release: () => void = () => {}
      const held = new Promise<void>((resolve) => (release = resolve))
      await page.route(`**${request.replace('?', '\\?')}`, async (route) => {
        await held
        await route.fulfill({ status: 502, json: {} })
      })
      const block = await openBlock(page)
      await expect(block.getByTestId('recommendations-loading')).toBeVisible()
      release()
      await expect(block.getByText('Не удалось загрузить рекомендации.')).toBeVisible()
      await expect(page.getByRole('heading', { level: 1, name: 'Зимнее чтение' })).toBeVisible()
      await expectNoHorizontalScroll(page)

      await page.unrouteAll()
      await press(block.getByRole('button', { name: 'Повторить' }))
      await expect(block.getByTestId('recommendation')).toHaveCount(6)
    })
  })
})
