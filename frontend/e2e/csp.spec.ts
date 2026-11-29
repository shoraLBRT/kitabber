import { expect, test } from '@playwright/test'
import { waitForHydration } from './fixtures'

// The Content-Security-Policy of the site (#497, ADR-0141) in both profiles. The shared fixture (e2e/fixtures.ts) fails
// every other test on a breach of the policy; this one uses Playwright's own page, because it breaches it on purpose.

test.describe('политика безопасности содержимого', () => {
  test('страница отдаёт политику с новым nonce, и её скрипты Nuxt работают', async ({ page }) => {
    const first = await page.goto('/')
    const policy = first!.headers()['content-security-policy']
    expect(policy).toBeDefined()
    for (const directive of [
      "default-src 'self'",
      "frame-ancestors 'none'",
      "object-src 'none'",
      "base-uri 'self'",
      "frame-src 'self' https://www.youtube-nocookie.com https://rutube.ru https://vk.com https://t.me https://player.vimeo.com",
      // The fake API stands for the API on its own origin (playwright.config.ts): calls, the hub, pictures, video.
      "connect-src 'self' http://127.0.0.1:3102 ws://127.0.0.1:3102",
      "img-src 'self' data: blob: http://127.0.0.1:3102",
      "media-src 'self' blob: http://127.0.0.1:3102",
      "form-action 'self' http://127.0.0.1:3101",
    ])
      expect(policy).toContain(directive)
    const nonce = /script-src 'self' 'nonce-([^']+)'/.exec(policy!)?.[1]
    expect(nonce).toBeTruthy()
    // Nuxt's inline scripts carry the nonce, so the page hydrates.
    await waitForHydration(page)
    expect(await page.locator(`script[nonce]`).count()).toBeGreaterThan(0)

    const second = await page.goto('/')
    expect(second!.headers()['content-security-policy']).not.toContain(`'nonce-${nonce}'`)
  })

  test('сайт может встроить в рамку только предпросмотр поста, остальные страницы — никто (ADR-0149)', async ({
    page,
  }) => {
    const preview = await page.goto('/write/preview/0195f3a0-0000-7000-8000-0000000000cc')
    expect(preview!.headers()['content-security-policy']).toContain("frame-ancestors 'self'")
    for (const path of ['/write', '/u/boris/0195f3a0-0000-7000-8000-0000000000cc']) {
      const other = await page.goto(path)
      expect(other!.headers()['content-security-policy']).toContain("frame-ancestors 'none'")
    }
  })

  test('внедрённый скрипт без nonce не выполняется', async ({ page }) => {
    await page.goto('/')
    await waitForHydration(page)
    const violation = await page.evaluate(
      () =>
        new Promise<string>((resolve) => {
          document.addEventListener('securitypolicyviolation', (event) => resolve(event.effectiveDirective), {
            once: true,
          })
          const script = document.createElement('script')
          script.textContent = 'window.__injected = true'
          document.body.append(script)
        }),
    )
    expect(violation).toBe('script-src-elem')
    expect(await page.evaluate(() => (window as { __injected?: boolean }).__injected)).toBeUndefined()
  })
})
