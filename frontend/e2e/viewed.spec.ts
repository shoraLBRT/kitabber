import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// «Скрывать просмотренные» and «Просмотренные» (E08-10, FR-FEED, ADR-0195) in both profiles against the fake API
// (e2e/fake-api.mjs): with the setting on, a post opened from «Свежее» leaves the feed and is listed in «Просмотренные»;
// clearing the history empties the list and brings the post back. A guest is asked to sign in. The rules (the owner
// only, the lifetime, the view count kept, «Моя лента», the pin) are the backend's: ViewedFeedApiTests.

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

async function signIn(page: Page): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** The titles of the first page of «Свежее», rendered by the site's server for the signed-in person. */
async function freshTitles(page: Page): Promise<string[]> {
  await page.goto('/new')
  await expect(page.getByTestId('feed-list')).toBeVisible()
  return page.getByTestId('feed-card-title').allInnerTexts()
}

test.describe('просмотренные', () => {
  test('открытый пост уходит из ленты, виден в «Просмотренных» и возвращается после очистки', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/settings/feeds')
    await waitForHydration(page)
    const hide = page.getByTestId('feed-settings-viewed').getByRole('checkbox', {
      name: 'Скрывать просмотренные посты в лентах',
    })
    await expect(hide).not.toBeChecked()
    const save = page.waitForResponse(
      (response) =>
        response.url().includes('/bff/preferences/feeds') && response.request().method() === 'PUT',
    )
    await hide.check()
    expect((await save).status()).toBe(204)
    await expect(hide).toBeChecked()

    const before = await freshTitles(page)
    const title = before[0]!
    await waitForHydration(page)
    const opened = page.waitForResponse(
      (response) => response.url().endsWith('/bff/views') && response.request().method() === 'POST',
    )
    await press(page.getByTestId('feed-card-title').first())
    await expect(page.getByTestId('post')).toBeVisible()
    await opened

    expect(await freshTitles(page)).not.toContain(title)

    await page.goto('/viewed')
    await waitForHydration(page)
    await expect(page.getByRole('heading', { level: 1, name: 'Просмотренные' })).toBeVisible()
    await expect(page.getByTestId('feed-card-title')).toHaveText([title])
    await expectNoHorizontalScroll(page)

    await press(page.getByTestId('viewed-clear'))
    const dialog = page.getByRole('dialog', { name: 'Очистить историю просмотров?' })
    await expect(dialog).toBeVisible()
    await press(dialog.getByTestId('viewed-clear-confirm'))
    await expect(page.getByText('История просмотров очищена')).toBeVisible()
    await expect(page.getByTestId('feed-empty')).toContainText('Здесь появятся посты, которые вы откроете.')
    await expect(page.getByTestId('viewed-clear')).toHaveCount(0)

    expect(await freshTitles(page)).toContain(title)
  })

  test('гостю «Просмотренные» предлагают войти', async ({ page }) => {
    await page.goto('/viewed')
    await expect(page.getByTestId('viewed-guest')).toContainText('Войдите, и здесь появятся посты')
    await expectNoHorizontalScroll(page)
  })
})
