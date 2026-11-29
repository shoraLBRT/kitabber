import { expect, test } from '@playwright/test'

// Smoke test of the admin build in both profiles: the page opens without errors, shows the logo in the palette of
// the tokens, sends its Content-Security-Policy and breaches none of it, and does not scroll sideways.
test('админка открывается', async ({ page }) => {
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  page.on('console', (message) => {
    if (message.type() === 'error') errors.push(message.text())
  })
  // Any breach of the Content-Security-Policy (#497, ADR-0141) fails the test.
  await page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (event) =>
      console.error(`CSP violation: ${event.effectiveDirective} blocked ${event.blockedURI || 'inline'}`),
    )
  })

  const response = await page.goto('/')
  const policy = response!.headers()['content-security-policy']
  for (const directive of [
    "default-src 'self'",
    "script-src 'self'",
    "frame-ancestors 'none'",
    "object-src 'none'",
  ])
    expect(policy).toContain(directive)
  await expect(page.locator('header svg').first()).toBeVisible()
  await expect(page.locator('body')).toHaveCSS('background-color', 'rgb(247, 246, 242)')
  const { scrollWidth, innerWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }))
  expect(scrollWidth).toBe(innerWidth)
  expect(errors).toEqual([])
})
