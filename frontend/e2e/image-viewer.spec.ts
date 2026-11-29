import type { CDPSession, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Acceptance of E06-05 (#126, ADR-0134) on a post of pictures of the fake API (e2e/fake-api.mjs: a photo and a gallery
// of three), in both profiles: a picture opens the full-screen viewer; the arrows page a gallery, Esc and the close
// button close it, and the focus goes back to the picture. On the desktop the wheel zooms; on the phone a finger's
// swipe pages and a swipe down closes, and two fingers pinch (Chromium's touch input). The address never changes.
const address = '/u/anna/0195f3a0-0000-7000-8000-0000000000ca'

const viewer = (page: Page) => page.getByRole('dialog', { name: 'Просмотр фото' })
const counter = (page: Page) => page.getByTestId('image-viewer-counter')
const frame = (page: Page) => page.getByTestId('image-viewer-frame')
const scale = async (page: Page) => Number(await frame(page).getAttribute('data-scale'))

async function openPost(page: Page) {
  await page.goto(address)
  await waitForHydration(page)
  await expect(page.getByTestId('post-gallery-open')).toHaveCount(3)
}

/** Finger input of Chromium: each step is a list of touch points, the last lifts them all. */
async function touch(cdp: CDPSession, steps: { x: number; y: number }[][]) {
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: steps[0]! })
  for (const points of steps.slice(1))
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: points })
  // The finger stops before it lifts: a quick flick starts a fling, and Chromium swallows the tap that stops one.
  await new Promise((resolve) => setTimeout(resolve, 120))
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: steps.at(-1)! })
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
}

/** One finger moved from `from` by (dx, dy) in ten steps. */
const swipe = (from: { x: number; y: number }, dx: number, dy: number) =>
  Array.from({ length: 11 }, (_, step) => [{ x: from.x + (dx * step) / 10, y: from.y + (dy * step) / 10 }])

test.describe('просмотрщик фото', () => {
  test('галерея листается стрелками, Esc закрывает, фокус возвращается, адрес не меняется', async ({
    page,
  }) => {
    await openPost(page)
    const url = page.url()
    const second = page.getByTestId('post-gallery-open').nth(1)
    await expect(second).toHaveAccessibleName('Открыть на весь экран: Фото 2 из 3')
    await press(second)

    await expect(viewer(page)).toBeVisible()
    await expect(counter(page)).toHaveText('2 из 3')
    await expect(viewer(page).getByRole('img', { name: 'Фото 2 из 3' })).toBeVisible()
    await expect(viewer(page).getByTestId('image-viewer-picture')).toHaveAttribute(
      'srcset',
      /-1920\.webp 1920w$/,
    )
    await expect(viewer(page)).toContainText('Три фото')
    await expect(page.getByRole('button', { name: 'Закрыть просмотр' })).toBeFocused()

    await page.keyboard.press('ArrowRight')
    await expect(counter(page)).toHaveText('3 из 3')
    await expect(viewer(page).getByRole('button', { name: 'Следующее фото' })).toHaveCount(0)
    await page.keyboard.press('ArrowLeft')
    await page.keyboard.press('ArrowLeft')
    await expect(counter(page)).toHaveText('1 из 3')
    await press(viewer(page).getByRole('button', { name: 'Следующее фото' }))
    await expect(counter(page)).toHaveText('2 из 3')

    await page.keyboard.press('+')
    await expect.poll(() => scale(page)).toBe(1.5)
    await page.keyboard.press('-')
    await expect.poll(() => scale(page)).toBe(1)

    await page.keyboard.press('Escape')
    await expect(viewer(page)).toHaveCount(0)
    if (!isTouch()) await expect(second).toBeFocused()
    expect(page.url()).toBe(url)
  })

  test('одиночное фото открывается без листания и закрывается кнопкой', async ({ page }) => {
    await openPost(page)
    const url = page.url()
    await press(page.getByTestId('post-image-open'))
    await expect(viewer(page)).toBeVisible()
    await expect(viewer(page).getByRole('img', { name: 'Одно фото' })).toBeVisible()
    await expect(counter(page)).toHaveCount(0)
    await expect(viewer(page).getByRole('button', { name: 'Следующее фото' })).toHaveCount(0)
    await page.keyboard.press('ArrowRight')
    await expect(viewer(page).getByRole('img', { name: 'Одно фото' })).toBeVisible()
    await press(page.getByRole('button', { name: 'Закрыть просмотр' }))
    await expect(viewer(page)).toHaveCount(0)
    expect(page.url()).toBe(url)
  })

  test('колесо мыши масштабирует фото у курсора', async ({ page }) => {
    test.skip(isTouch(), 'колесо — на десктопе; на телефоне масштаб щипком')
    await openPost(page)
    await press(page.getByTestId('post-gallery-open').first())
    await expect(counter(page)).toHaveText('1 из 3')
    const stage = (await page.getByTestId('image-viewer-stage').boundingBox())!
    await page.mouse.move(stage.x + stage.width / 2 + 100, stage.y + stage.height / 2)
    await page.mouse.wheel(0, -300)
    await expect.poll(() => scale(page)).toBeGreaterThan(1.5)
    await expect(viewer(page)).toHaveAttribute('data-zoomed', '')
    await page.mouse.wheel(0, 3000)
    await expect.poll(() => scale(page)).toBe(1)
  })

  test('на телефоне свайп листает, щипок масштабирует, жест вниз закрывает', async ({ page }) => {
    test.skip(!isTouch(), 'жесты пальцами — на сенсорном экране')
    await openPost(page)
    const url = page.url()
    await press(page.getByTestId('post-gallery-open').first())
    await expect(counter(page)).toHaveText('1 из 3')
    const stage = (await page.getByTestId('image-viewer-stage').boundingBox())!
    const centre = { x: stage.x + stage.width / 2, y: stage.y + stage.height / 2 }
    const cdp = await page.context().newCDPSession(page)

    await touch(cdp, swipe({ x: centre.x + 120, y: centre.y }, -240, 0))
    await expect(counter(page)).toHaveText('2 из 3')
    await touch(cdp, swipe({ x: centre.x - 120, y: centre.y }, 240, 10))
    await expect(counter(page)).toHaveText('1 из 3')

    // Two fingers 60 px apart moved to 180 px apart: three times larger.
    await touch(
      cdp,
      Array.from({ length: 11 }, (_, step) => {
        const half = 30 + 6 * step
        return [
          { x: centre.x - half, y: centre.y, id: 1 },
          { x: centre.x + half, y: centre.y, id: 2 },
        ]
      }),
    )
    await expect.poll(() => scale(page)).toBeGreaterThan(2)
    const pinched = await scale(page)
    await page.getByRole('button', { name: 'Уменьшить' }).tap()
    await expect.poll(() => scale(page)).toBeLessThan(pinched)
    // A zoomed picture is moved by a finger, not paged.
    const halved = await scale(page)
    await touch(cdp, swipe(centre, -150, 0))
    await expect(counter(page)).toHaveText('1 из 3')
    await page.getByRole('button', { name: 'Уменьшить' }).tap()
    await expect.poll(() => scale(page)).toBeLessThan(halved)
    await page.keyboard.press('0')
    await expect.poll(() => scale(page)).toBe(1)

    await touch(cdp, swipe(centre, 0, 200))
    await expect(viewer(page)).toHaveCount(0)
    await cdp.detach()
    expect(page.url()).toBe(url)
  })
})
