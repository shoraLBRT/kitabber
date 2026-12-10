import { readFile } from 'node:fs/promises'
import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The statistics of a blog (E16-20, FR-STATS, ADR-0252) in both profiles against the fake API (e2e/fake-api.mjs): the
// owner opens «Статистика» on their blog's page — the page shows the totals of the last 30 days, the chart and the
// table by day, the top posts, and downloads both as CSV; a shorter period changes the numbers. Someone else's blog
// answers that only the owner sees them, and a guest is asked to sign in. The counting and the rights are tested by the
// backend (BlogStatsApiTests), the states of the page in tests/stats/blog-stats.spec.ts.

const annaBlog = '0195f3a0-0000-7000-8000-0000000000b1'
const borisBlog = '0195f3a0-0000-7000-8000-0000000000b2'

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

test.use({ actionTimeout: 10_000 })

test.describe('статистика блога', () => {
  test('владелец открывает статистику со страницы блога, выбирает период и скачивает CSV', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/u/anna')
    await waitForHydration(page)
    await press(
      page
        .getByTestId('blog')
        .getByRole('group', { name: 'Управление блогом' })
        .getByRole('link', { name: 'Статистика', exact: true }),
    )
    await page.waitForURL((url) => url.pathname === `/stats/blog/${annaBlog}`)

    const stats = page.getByTestId('blog-stats')
    await expect(stats.getByRole('heading', { level: 1, name: 'Статистика блога' })).toBeVisible()
    await expect(page.getByTestId('stats-opens')).toHaveText('120')
    await expect(page.getByTestId('stats-subscribers')).toHaveText('250')
    await expect(page.getByTestId('stats-new-subscribers')).toHaveText('30')
    await expect(page.getByTestId('stats-chart').locator('rect')).toHaveCount(30)
    await expect(page.getByTestId('stats-top').locator('tbody tr')).toHaveCount(3)
    await expect(page.getByTestId('stats-top').locator('tbody tr').first()).toContainText(
      '=Про котов; и собак',
    )
    await expect(page.getByTestId('stats-days').locator('tbody tr')).toHaveCount(30)
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await press(page.getByTestId('stats-preset-7'))
    await expect(page.getByTestId('stats-opens')).toHaveText('28')
    await expect(page.getByTestId('stats-chart').locator('rect')).toHaveCount(7)

    const days = page.waitForEvent('download')
    await press(page.getByTestId('stats-download-days'))
    const daysFile = await days
    expect(daysFile.suggestedFilename()).toMatch(/^blog-stats-days-\d{4}-\d{2}-\d{2}-\d{4}-\d{2}-\d{2}\.csv$/)
    const daysText = await readFile((await daysFile.path())!, 'utf8')
    const daysLines = daysText
      .replace(/^\uFEFF/, '')
      .trimEnd()
      .split('\r\n')
    expect(daysLines[0]).toBe('День;Открытия;Показы в лентах;Дочитывания;Новые подписчики')
    expect(daysLines).toHaveLength(8)
    expect(daysLines[1]).toMatch(/^\d{4}-\d{2}-\d{2};4;10;1;1$/)

    const top = page.waitForEvent('download')
    await press(page.getByTestId('stats-download-top'))
    const topText = await readFile((await (await top).path())!, 'utf8')
    expect(topText).toContain(
      `1;"'=Про котов; и собак";2026-11-20;28;35;0;0195f3a0-0000-7000-8000-0000000000f1`,
    )
    await expectNoHorizontalScroll(page)
  })
})

test.describe('статистика чужого блога', () => {
  // The site's server answers the API's 403, which the browser logs as a failed load.
  test.use({ missingResources: [`id=${borisBlog}`] })

  test('чужую статистику не показывает, гостя просит войти', async ({ page }) => {
    await page.goto(`/stats/blog/${borisBlog}`)
    await waitForHydration(page)
    await expect(page.getByTestId('stats-guest')).toBeVisible()

    await signIn(page)
    await page.goto(`/stats/blog/${borisBlog}`)
    await waitForHydration(page)
    await expect(page.getByTestId('stats-forbidden')).toContainText('только его владелец')
    await expectNoHorizontalScroll(page)
  })
})
