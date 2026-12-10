import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The statistics of a post (E16-19, FR-STATS, ADR-0251) in both profiles against the fake API (e2e/fake-api.mjs): the
// author opens «Статистика» from the «…» menu of their post carried over from Telegram — the page marks it, shows the
// totals of the last 30 days, the openings from Telegram apart, and the days; a shorter period changes the numbers.
// Someone else's post answers that only the author sees them, and a guest is asked to sign in. The counting, the delay
// and the rights are tested by the backend (PostStatsApiTests), the states of the page in tests/stats/post-stats.spec.ts.

const carried = '/u/anna/0195f3a0-0000-7000-8000-0000000000e8'
const carriedId = '0195f3a0-0000-7000-8000-0000000000e8'
const othersId = '0195f3a0-0000-7000-8000-0000000000c3'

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

test.describe('статистика поста', () => {
  test('автор открывает статистику из меню и выбирает период', async ({ page }) => {
    await signIn(page)
    await page.goto(carried)
    await waitForHydration(page)
    const items = await openMenu(page)
    await press(items.filter({ hasText: 'Статистика' }))
    await page.waitForURL((url) => url.pathname === `/stats/${carriedId}`)

    const stats = page.getByTestId('post-stats')
    await expect(stats.getByRole('heading', { level: 1, name: 'Статистика поста' })).toBeVisible()
    await expect(page.getByTestId('stats-telegram')).toBeVisible()
    await expect(page.getByTestId('stats-impressions')).toHaveText('300')
    await expect(page.getByTestId('stats-opens')).toHaveText('90')
    await expect(page.getByTestId('stats-read-throughs')).toHaveText('30')
    await expect(page.getByTestId('stats-sources').locator('tbody tr').first()).toContainText('Telegram')
    await expect(page.getByTestId('stats-days').locator('tbody tr')).toHaveCount(30)
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await press(page.getByTestId('stats-preset-7'))
    await expect(page.getByTestId('stats-opens')).toHaveText('21')
    await expect(page.getByTestId('stats-days').locator('tbody tr')).toHaveCount(7)
    await expect(page.getByTestId('stats-preset-7')).toHaveAttribute('aria-pressed', 'true')

    await press(page.getByTestId('stats-preset-custom'))
    await page.getByTestId('stats-from').fill('2026-11-01')
    await page.getByTestId('stats-to').fill('2026-11-10')
    await press(page.getByTestId('stats-apply'))
    await expect(page.getByTestId('stats-days').locator('tbody tr')).toHaveCount(10)
    await expect(page.getByTestId('stats-impressions')).toHaveText('100')
    await expectNoHorizontalScroll(page)
  })
})

test.describe('статистика чужого поста', () => {
  // The site's server answers the API's 403, which the browser logs as a failed load.
  test.use({ missingResources: [`id=${othersId}`] })

  test('чужую статистику не показывает, гостя просит войти', async ({ page }) => {
    await page.goto(`/stats/${othersId}`)
    await waitForHydration(page)
    await expect(page.getByTestId('stats-guest')).toBeVisible()

    await signIn(page)
    await page.goto(`/stats/${othersId}`)
    await waitForHydration(page)
    await expect(page.getByTestId('stats-forbidden')).toContainText('только его автор')
    await expectNoHorizontalScroll(page)
  })
})
