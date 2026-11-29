import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The video player (E06-07, #128, ADR-0137) in both profiles against the fake API (e2e/fake-api.mjs), on the feed of
// #видео: two posts, each with a ready video. In a feed the most visible video plays muted while in view, one at a
// time; a press on it turns the sound on; the quality menu lists the master playlist's qualities and «Авто»; the
// account's setting turns the autoplay off. The e2e Chromium has no H.264, so nothing is decoded: the page is told it
// plays HLS itself, and `play`/`pause` of media elements only send their events — the tests read the player's state
// (`data-*`) and the playlist it opened, never pixels. The rules of which video plays are unit-tested
// (tests/post/video-player.spec.ts).

/** Media elements that «play» without decoding: HLS by the browser itself, play and pause by their events only. */
function stubMedia(): void {
  Object.defineProperty(HTMLMediaElement.prototype, 'canPlayType', {
    configurable: true,
    value: (type: string) => (/mpegurl/i.test(type) ? 'maybe' : ''),
  })
  const playing = new WeakSet<HTMLMediaElement>()
  Object.defineProperty(HTMLMediaElement.prototype, 'paused', {
    configurable: true,
    get(this: HTMLMediaElement) {
      return !playing.has(this)
    },
  })
  HTMLMediaElement.prototype.play = function (this: HTMLMediaElement) {
    if (!playing.has(this)) {
      playing.add(this)
      this.dispatchEvent(new Event('play'))
    }
    return Promise.resolve()
  }
  HTMLMediaElement.prototype.pause = function (this: HTMLMediaElement) {
    if (playing.delete(this)) this.dispatchEvent(new Event('pause'))
  }
  // The browser cannot read the stream; its media errors are not the player's.
  window.addEventListener(
    'error',
    (event) => {
      if (event.target instanceof HTMLMediaElement) event.stopImmediatePropagation()
    },
    true,
  )
}

const feedPath = `/tags/${encodeURIComponent('видео')}`

function newClient(): string {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return `10.${octet()}.${octet()}.${octet()}`
}

const players = (page: Page) => page.getByTestId('feed-card').getByTestId('video-player')

async function openFeed(page: Page): Promise<void> {
  await page.goto(feedPath)
  await waitForHydration(page)
  await expect(players(page)).toHaveCount(2)
}

test.describe('видеоплеер', () => {
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(stubMedia)
  })

  test('в ленте играет без звука только видимое видео, по нажатию — со звуком', async ({ page }) => {
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
    await openFeed(page)
    const [first, second] = [players(page).nth(0), players(page).nth(1)]
    await expect(first).toHaveAttribute('data-autoplay', 'on')
    await expect(first).toHaveAttribute('data-playing', 'true')
    await expect(first).toHaveAttribute('data-muted', 'true')
    await expect(first.locator('video')).toHaveAttribute('src', /\/video\/master\.m3u8$/)
    await expect(second).toHaveAttribute('data-playing', 'false')

    // The page scrolls the first video off the screen: it stops, and the second one, now in view, plays.
    await page.addStyleTag({ content: 'body { padding-bottom: 200vh; }' })
    await first.evaluate((element) =>
      window.scrollTo(0, element.getBoundingClientRect().bottom + window.scrollY + 1),
    )
    await expect(first).toHaveAttribute('data-playing', 'false')
    await expect(second).toHaveAttribute('data-playing', 'true')
    await expect(second).toHaveAttribute('data-muted', 'true')

    await press(second.locator('video'))
    await expect(second).toHaveAttribute('data-muted', 'false')
    await expect(second).toHaveAttribute('data-playing', 'true')
    await expect(second.getByRole('button', { name: 'Выключить звук' })).toBeVisible()
  })

  test('качество переключается из меню, и обратно на «Авто»', async ({ page }) => {
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
    await openFeed(page)
    const first = players(page).nth(0)
    await expect(first).toHaveAttribute('data-playing', 'true')
    const video = first.locator('video')

    const quality = first.getByRole('button', { name: 'Качество: Авто' })
    await press(quality)
    const menu = first.getByRole('menu', { name: 'Качество видео' })
    await expect(menu.getByRole('menuitemradio')).toHaveText(['Авто', '1080p', '720p', '360p'])
    await expect(menu.getByRole('menuitemradio', { name: 'Авто' })).toHaveAttribute('aria-checked', 'true')
    await press(menu.getByRole('menuitemradio', { name: '720p' }))
    await expect(video).toHaveAttribute('src', /\/video\/720p\.m3u8$/)
    await expect(first).toHaveAttribute('data-quality', '720p')
    await expect(menu).toBeHidden()

    // By keyboard: the menu opens on the chosen quality, the arrows move, Enter chooses.
    const chosen = first.getByRole('button', { name: 'Качество: 720p' })
    await chosen.focus()
    await page.keyboard.press('Enter')
    await expect(menu.getByRole('menuitemradio', { name: '720p' })).toBeFocused()
    await page.keyboard.press('ArrowUp')
    await page.keyboard.press('ArrowUp')
    await expect(menu.getByRole('menuitemradio', { name: 'Авто' })).toBeFocused()
    await page.keyboard.press('Enter')
    await expect(video).toHaveAttribute('src', /\/video\/master\.m3u8$/)
    await expect(first).toHaveAttribute('data-quality', 'auto')
    await expect(first.getByRole('button', { name: 'Качество: Авто' })).toBeFocused()

    await page.keyboard.press('Shift+Tab')
    await page.keyboard.press('Shift+Tab')
    await page.keyboard.press('Shift+Tab')
    await expect(first.getByRole('button', { name: 'Пауза' })).toBeFocused()
    await page.keyboard.press('Space')
    await expect(first).toHaveAttribute('data-playing', 'false')
  })

  test('настройка аккаунта выключает автопроигрывание; видео играет по нажатию со звуком', async ({
    page,
  }) => {
    await page.setExtraHTTPHeaders({ 'x-forwarded-for': newClient() })
    await page.goto(isTouch() ? '/menu' : '/')
    const login = isTouch()
      ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
      : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
    await press(login)
    await page.waitForURL((url) => url.pathname === '/')
    await page.goto('/settings/feeds')
    await waitForHydration(page)
    const autoplay = page.getByTestId('feed-settings-video').getByRole('checkbox')
    await expect(autoplay).toBeChecked()
    const save = page.waitForResponse(
      (response) =>
        response.url().includes('/bff/preferences/feeds') && response.request().method() === 'PUT',
    )
    await press(page.getByText('Проигрывать видео в лентах сразу, без звука'))
    expect((await save).status()).toBe(204)
    await expect(autoplay).not.toBeChecked()

    await openFeed(page)
    const first = players(page).nth(0)
    await expect(first).toHaveAttribute('data-autoplay', 'off')
    await expect(players(page).nth(1)).toHaveAttribute('data-autoplay', 'off')
    await expect(first).toHaveAttribute('data-playing', 'false')
    await expect(first.getByTestId('post-video-poster')).toBeVisible()

    await press(first.getByRole('button', { name: 'Смотреть' }))
    await expect(first).toHaveAttribute('data-playing', 'true')
    await expect(first).toHaveAttribute('data-muted', 'false')
    await expect(first.getByRole('button', { name: 'Во весь экран' })).toBeVisible()
    await expect(first.getByRole('slider', { name: 'Перемотка' })).toBeVisible()
  })
})
