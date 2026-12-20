import type { Locator, Page } from '@playwright/test'
import { box, expect, expectNoHorizontalScroll, test, waitForHydration } from './fixtures'

// The post's page does not jump when its late parts turn out to be empty, which is the usual case (#735): «Репосты» and
// «Ответы» are as high while they load as when there are none, and the summary and the reading aloud take no place until
// there is something to show. The answers are held, so both layouts are measured. In both profiles against the fake API.

// «Зимнее чтение»: no reposts, no replies, no summary and no reading aloud; «Читайте также» closes the page.
const path = '/u/boris/0195f3a0-0000-7000-8000-0000000002c0'

/** Holds the answers of the site's server at `paths` until the returned function is called. */
async function hold(page: Page, ...paths: string[]): Promise<() => void> {
  let release: () => void = () => {}
  const held = new Promise<void>((resolve) => (release = resolve))
  for (const name of paths)
    await page.route(`**/bff/${name}?*`, async (route) => {
      await held
      await route.continue()
    })
  return release
}

/** How far `lower` starts below `upper`, whatever the scroll and whatever is above them; read in one call. */
async function distance(upper: Locator, lower: Locator): Promise<number> {
  const below = await lower.elementHandle()
  return upper.evaluate(
    (element, other) => other!.getBoundingClientRect().top - element.getBoundingClientRect().top,
    below,
  )
}

test.describe('страница поста не сдвигается', () => {
  test('пустые «Репосты» и «Ответы» не двигают то, что ниже', async ({ page }) => {
    const release = await hold(page, 'reposts', 'replies')
    await page.goto(path)
    await waitForHydration(page)
    const reposts = page.getByTestId('reposts')
    const replies = page.getByTestId('replies')
    const next = page.getByTestId('recommendations')
    await next.scrollIntoViewIfNeeded()
    await expect(page.getByTestId('reposts-loading')).toBeVisible()
    await expect(page.getByTestId('replies-loading')).toBeVisible()
    const toReplies = await distance(reposts, replies)
    const toNext = await distance(reposts, next)

    release()
    await expect(page.getByTestId('reposts-empty')).toBeVisible()
    await expect(page.getByTestId('replies-empty')).toBeVisible()
    expect(await distance(reposts, replies)).toBeCloseTo(toReplies, 0)
    expect(await distance(reposts, next)).toBeCloseTo(toNext, 0)
    await expectNoHorizontalScroll(page)
  })

  test('пустые краткое содержание и озвучка не двигают текст поста', async ({ page }) => {
    const release = await hold(page, 'post-summary', 'post-audio')
    await page.goto(path)
    await waitForHydration(page)
    const summary = page.getByTestId('post-summary-loading')
    const audio = page.getByTestId('post-audio-loading')
    await expect(summary).toBeAttached()
    await expect(audio).toBeAttached()
    const text = page.getByTestId('post').getByText('Книга на длинный вечер.').first()
    const before = await box(text)

    release()
    await expect(summary).toHaveCount(0)
    await expect(audio).toHaveCount(0)
    expect((await box(text)).y).toBeCloseTo(before.y, 0)
  })
})
