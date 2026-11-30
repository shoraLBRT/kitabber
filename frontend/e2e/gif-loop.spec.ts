import { expect, test, waitForHydration } from './fixtures'

// Acceptance of E06-08 (#143, ADR-0164) on a post of the fake API with an animated GIF whose looping video is ready
// (e2e/fake-api.mjs), in both profiles: the reader gets a muted looping inline video in the picture's box, the WebM
// offered before the MP4 and the picture as its poster; it plays by itself on the screen, and stays on the poster with
// reduced motion. Chromium of the tests plays no H.264 and the files are stand-ins, so the element is checked, not the
// playback.
const address = '/u/anna/0195f3a0-0000-7000-8000-0000000001a4'

test('анимированная GIF показывается зацикленным видео без звука поверх картинки', async ({ page }) => {
  await page.goto(address)
  await waitForHydration(page)
  const video = page.getByTestId('post-block-image').getByTestId('ui-image-loop')

  await expect(video).toHaveAttribute('data-playing', 'true')
  await expect(video).toHaveAttribute('autoplay', '')
  await expect(video).toHaveAttribute('loop', '')
  await expect(video).toHaveAttribute('playsinline', '')
  await expect(video).toHaveAttribute('poster', /\/__images\//)
  await expect(video).toHaveAttribute('width', '480')
  expect(await video.evaluate((element: HTMLVideoElement) => element.muted)).toBe(true)
  const types = await video
    .locator('source')
    .evaluateAll((sources) =>
      sources.map((source) => [
        source.getAttribute('type'),
        new URL((source as HTMLSourceElement).src).pathname,
      ]),
    )
  expect(types).toEqual([
    ['video/webm', '/api/v1/media/loop-gif/loop/loop.webm'],
    ['video/mp4', '/api/v1/media/loop-gif/loop/loop.mp4'],
  ])
  // The box keeps the picture's proportions: nothing jumps when the video starts.
  const box = (await video.boundingBox())!
  expect(Math.abs(box.width / box.height - 480 / 270)).toBeLessThan(0.02)
})

test('при уменьшении движения GIF-видео не играет само', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.goto(address)
  await waitForHydration(page)
  const video = page.getByTestId('post-block-image').getByTestId('ui-image-loop')

  await expect(video).toHaveAttribute('data-playing', 'false')
  await expect(video).not.toHaveAttribute('autoplay')
  expect(await video.evaluate((element: HTMLVideoElement) => element.paused)).toBe(true)
})
