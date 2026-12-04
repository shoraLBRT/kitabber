import { expect, type Page } from '@playwright/test'

// The sign-in and the layout checks the panel's e2e tests share (#160, #167), against e2e/fake-platform.mjs.
export const platform = 'http://127.0.0.1:4175'

export async function signInAs(page: Page, role: 'user' | 'moderator' | 'editor' | 'admin') {
  await page.context().addCookies([{ name: 'fake_role', value: role, url: platform }])
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  await page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (event) =>
      console.error(`CSP violation: ${event.effectiveDirective} blocked ${event.blockedURI || 'inline'}`),
    )
  })
  page.on('console', (message) => {
    if (message.type() === 'error' && message.text().startsWith('CSP')) errors.push(message.text())
  })
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Панель управления' })).toBeVisible()
  const authorize = page.waitForRequest((r) => r.url().startsWith(`${platform}/connect/authorize`))
  const callback = page.waitForRequest((r) => new URL(r.url()).pathname === '/auth/callback')
  await page.getByRole('button', { name: 'Войти' }).click()
  const query = new URL((await authorize).url()).searchParams
  expect(query.get('client_id')).toBe('admin')
  expect(query.get('code_challenge_method')).toBe('S256')
  expect(query.get('scope')).toBe('openid offline_access')
  // The provider sends the page back to the panel's callback, which spends the code and leaves for '/'.
  await callback
  await expect(page.getByText('Входим…')).toHaveCount(0)
  return errors
}

export async function noSideScroll(page: Page) {
  const { scrollWidth, innerWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }))
  expect(scrollWidth).toBe(innerWidth)
}
