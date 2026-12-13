import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import {
  endSession,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  press,
  test,
  waitForHydration,
} from './fixtures'

// The reading of a long post aloud (E17-12, ADR-0272) in both profiles against the fake API (e2e/fake-api.mjs): a
// reader gets «Послушать пост» above the text — the browser's player, not playing by itself, reachable from the
// keyboard, with the mark «Озвучено автоматически»; a short post shows nothing; the read shows a hidden status while it
// waits and a failure with «Повторить». The author turns the reading off — readers stop seeing it at once — and on again.
// The rules are tested by the backend (PostAudioApiTests, PostAudioWorkersTests), the block's states in
// tests/post/post-audio.spec.ts.

const audioPostId = '0195f3a0-0000-7000-8000-0000000000ea'
const audioPost = `/u/anna/${audioPostId}`
const shortPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** A client address of its own: the fake keeps the author's switch per address, so the profiles do not race. */
async function ownAddress(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
}

test.use({ actionTimeout: 10_000 })

test.describe('озвучка поста', () => {
  test('читатель видит плеер с пометкой, у короткого поста его нет', async ({ page }) => {
    await page.goto(audioPost)
    await waitForHydration(page)

    const block = page.getByTestId('post-audio')
    await expect(block.getByRole('heading', { level: 2, name: 'Послушать пост' })).toBeVisible()
    const player = page.getByTestId('post-audio-player')
    await expect(player).toHaveAttribute('aria-label', 'Озвучка поста «Как мы строили теплицу»')
    await expect(player).toHaveAttribute(
      'src',
      /^http:\/\/127\.0\.0\.1:3102\/api\/v1\/media\/[0-9a-f-]{36}\/audio$/,
    )
    await expect(player).toHaveAttribute('preload', 'none')
    await expect(player).not.toHaveAttribute('autoplay')
    expect(await player.evaluate((audio: HTMLAudioElement) => audio.paused)).toBe(true)
    await expect(page.getByTestId('post-audio-mark')).toHaveText('Озвучено автоматически')
    await expect(page.getByTestId('post-audio-switch')).toHaveCount(0)
    // The browser's own controls take the keyboard focus.
    await player.focus()
    await expect(player).toBeFocused()
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await page.goto(shortPost)
    await waitForHydration(page)
    await expect(page.getByTestId('post-header')).toBeVisible()
    await expect(page.getByTestId('post-audio-loading')).toHaveCount(0)
    await expect(page.getByTestId('post-audio')).toHaveCount(0)
    await expect(page.getByTestId('post-audio-error')).toHaveCount(0)
  })

  test('плеер помещается на экране шириной 320 px', async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 640 })
    await page.goto(audioPost)
    await waitForHydration(page)

    const player = page.getByTestId('post-audio-player')
    await expect(player).toBeVisible()
    const box = await player.boundingBox()
    expect(box!.x).toBeGreaterThanOrEqual(0)
    expect(box!.x + box!.width).toBeLessThanOrEqual(320)
    await expectNoHorizontalScroll(page)
  })

  test('автор отключает озвучку — читатели сразу её не видят — и включает снова', async ({ page }) => {
    await ownAddress(page)
    await signIn(page)
    await page.goto(audioPost)
    await waitForHydration(page)

    const toggle = page.getByTestId('post-audio-switch')
    await expect(toggle).toHaveText('Отключить озвучку')
    await press(toggle)
    await expect(page.getByTestId('post-audio-off')).toContainText('читатели её не видят')
    await expect(page.getByTestId('post-audio-player')).toHaveCount(0)
    await expect(toggle).toHaveText('Включить озвучку')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    // A reader of the same address: hidden at once.
    await endSession(page)
    await page.goto(audioPost)
    await waitForHydration(page)
    await expect(page.getByTestId('post-audio-loading')).toHaveCount(0)
    await expect(page.getByTestId('post-audio')).toHaveCount(0)

    await signIn(page)
    await page.goto(audioPost)
    await waitForHydration(page)
    await press(page.getByTestId('post-audio-switch'))
    await expect(page.getByTestId('post-audio-player')).toBeVisible()
  })
})

test.describe('озвучка: загрузка и сбой', () => {
  // The failure below is the site's 502, which the browser logs as a failed load.
  test.use({ missingResources: [`post-audio?id=${audioPostId}`] })

  test('пока читается — скрытый статус, при сбое — «Повторить»', async ({ page }) => {
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/post-audio?*', async (route) => {
      await held
      await route.fulfill({ status: 502, body: '' })
    })
    await page.goto(audioPost)
    await waitForHydration(page)

    const loading = page.getByTestId('post-audio-loading')
    await expect(loading).toHaveAttribute('aria-busy', 'true')
    await expect(loading.getByRole('status')).toHaveText('Загружаем озвучку')
    release()

    const error = page.getByTestId('post-audio-error')
    await expect(error).toContainText('Не удалось загрузить озвучку')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await page.unroute('**/bff/post-audio?*')
    await press(error.getByRole('button', { name: 'Повторить' }))
    await expect(page.getByTestId('post-audio-player')).toBeVisible()
  })
})
