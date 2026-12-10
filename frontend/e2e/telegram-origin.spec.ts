import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, test, waitForHydration } from './fixtures'

// The mark of a post carried over from Telegram (E19-12, FR-TG-5, ADR-0244) in both profiles against the fake API: the
// post page shows «из Telegram» with the Telegram icon after the date, leading to the original in a new tab; a post
// written here has no mark. The card in the feeds and the hidden link are tested in Vitest (FeedCard.spec.ts), what the
// API decides — in PostOriginApiTests.

const carried = '/u/anna/0195f3a0-0000-7000-8000-0000000000e8'
const native = '/u/anna/0195f3a0-0000-7000-8000-0000000000c9'

test.describe('пометка «из Telegram»', () => {
  test('пост из канала помечен и ведёт на оригинал', async ({ page }) => {
    await page.goto(carried)
    await waitForHydration(page)

    const mark = page.getByTestId('telegram-mark')
    await expect(mark).toBeVisible()
    await expect(mark).toContainText('из Telegram')
    await expect(mark).toHaveAttribute('href', 'https://t.me/zapiski/42')
    await expect(mark).toHaveAttribute('target', '_blank')
    await expect(mark).toHaveAccessibleName(/из Telegram: оригинал в Telegram/)
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])
  })

  test('у поста платформы пометки нет', async ({ page }) => {
    await page.goto(native)
    await waitForHydration(page)

    await expect(page.getByTestId('post-date')).toBeVisible()
    await expect(page.getByTestId('telegram-mark')).toHaveCount(0)
  })
})
