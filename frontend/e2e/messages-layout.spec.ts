import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { box, expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The layout of «Сообщения» (E13-10, docs/spec.md section 5, ADR-0205) in both profiles against the fake API
// (e2e/fake-api.mjs), which keeps three dialogs per client address. A wide screen keeps the left menu and the right
// column, the list and then the dialog take the central column; a phone gives the dialog its whole screen with «назад».
function newClient() {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { address: `10.${octet()}.${octet()}.${octet()}`, id: randomUUID() }
}

async function signIn(page: Page): Promise<void> {
  const client = newClient()
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client.address, 'x-e2e-client': client.id })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  await waitForHydration(page)
}

async function openList(page: Page): Promise<void> {
  const item = isTouch()
    ? page.getByTestId('tab-bar').locator('[data-nav="messages"]')
    : page.getByTestId('shell-nav').locator('[data-nav="messages"]')
  await press(item)
  await page.waitForURL((url) => url.pathname === '/messages')
  await expect(page.getByTestId('dialog-list').getByTestId('dialog-link').first()).toBeVisible()
}

async function openBoris(page: Page): Promise<void> {
  await press(page.getByTestId('dialog-list').getByTestId('dialog-link').filter({ hasText: 'Борис' }))
  await page.waitForURL((url) => /^\/messages\/[0-9a-f-]{36}$/u.test(url.pathname))
  await expect(page.getByTestId('dialog-screen').getByTestId('dialog-peer')).toHaveText('Борис')
}

test.use({ actionTimeout: 10_000 })

test.describe('раскладка сообщений', () => {
  test('на десктопе список и диалог в центральной колонке, меню и правая колонка на месте', async ({
    page,
  }) => {
    test.skip(isTouch(), 'раскладка широкого экрана')
    await signIn(page)
    await openList(page)
    const menu = page.locator('[data-column="menu"]')
    const aside = page.locator('[data-column="aside"]')
    const feed = page.locator('[data-column="feed"]')
    await expect(menu).toBeVisible()
    await expect(aside).toBeVisible()
    const menuBefore = await box(menu)
    const asideBefore = await box(aside)
    const feedBox = await box(feed)
    const list = await box(page.getByTestId('dialog-list'))
    expect(list.x).toBeGreaterThanOrEqual(feedBox.x - 1)
    expect(list.x + list.width).toBeLessThanOrEqual(feedBox.x + feedBox.width + 1)

    await openBoris(page)
    await expect(page.getByTestId('shell-header')).toBeVisible()
    await expect(menu).toBeVisible()
    await expect(aside).toBeVisible()
    const menuAfter = await box(menu)
    const asideAfter = await box(aside)
    expect([menuAfter.x, menuAfter.width]).toEqual([menuBefore.x, menuBefore.width])
    expect([asideAfter.x, asideAfter.width]).toEqual([asideBefore.x, asideBefore.width])
    const dialog = await box(page.getByTestId('dialog-screen'))
    expect(dialog.x).toBeGreaterThanOrEqual(feedBox.x - 1)
    expect(dialog.x + dialog.width).toBeLessThanOrEqual(feedBox.x + feedBox.width + 1)
    await expectNoHorizontalScroll(page)

    await press(page.getByTestId('dialog-back'))
    await page.waitForURL((url) => url.pathname === '/messages')
    await expect(page.getByTestId('dialog-list')).toBeVisible()
  })

  test('на телефоне диалог занимает весь экран, «назад» возвращает к списку', async ({ page }) => {
    test.skip(!isTouch(), 'раскладка телефона')
    await signIn(page)
    await openList(page)
    await expect(page.getByTestId('tab-bar')).toBeVisible()

    await openBoris(page)
    await expect(page.getByTestId('shell-header')).toBeHidden()
    await expect(page.getByTestId('tab-bar')).toHaveCount(0)
    await expect(page.getByTestId('write-button')).toHaveCount(0)
    const viewport = page.viewportSize()!
    const dialog = await box(page.getByTestId('dialog-screen'))
    expect(dialog.x).toBeLessThanOrEqual(1)
    expect(dialog.width).toBeGreaterThanOrEqual(viewport.width - 2)
    expect(dialog.y).toBeLessThanOrEqual(16)
    expect(dialog.height).toBeGreaterThanOrEqual(viewport.height - 2)
    const composer = await box(page.getByTestId('dialog-composer'))
    expect(composer.y + composer.height).toBeLessThanOrEqual(viewport.height + 1)
    expect(composer.y + composer.height).toBeGreaterThanOrEqual(viewport.height - 32)
    const back = page.getByTestId('dialog-back')
    await expect(back).toBeVisible()
    const backBox = await box(back)
    expect(backBox.width).toBeGreaterThanOrEqual(44)
    expect(backBox.height).toBeGreaterThanOrEqual(44)
    await expectNoHorizontalScroll(page)

    await press(back)
    await page.waitForURL((url) => url.pathname === '/messages')
    await expect(page.getByTestId('dialog-list')).toBeVisible()
    await expect(page.getByTestId('tab-bar')).toBeVisible()
    await expect(page.getByTestId('shell-header')).toBeVisible()
  })
})
