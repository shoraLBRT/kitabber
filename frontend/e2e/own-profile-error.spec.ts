import { randomUUID } from 'node:crypto'
import { expect, press, test, waitForHydration } from './fixtures'

// The pages that read the own profile on the server, when it did not load (#596): the error the server rendered stays
// while the page hydrates (a mismatch fails the test, e2e/fixtures.ts), the browser does not ask again by itself, and
// «Повторить» does. The fake API knows no profile of a new account (`x-fake-account`), so the read fails for real.
const fakeApi = 'http://127.0.0.1:3102'
// The owner of «Анна» (e2e/fake-oidc-provider.mjs): a real answer for the retry that succeeds.
const owner = '0195f3a0-0000-7000-8000-000000000001'
const token = `e30.${Buffer.from(JSON.stringify({ sub: owner })).toString('base64url')}.e30`

// The browser's line about the retry that fails; the number of requests is checked below.
test.use({ missingResources: ['/bff/own-profile'] })

for (const { path, error, loaded } of [
  { path: '/onboarding', error: 'onboarding-error', loaded: 'onboarding' },
  { path: '/settings/blog', error: 'settings-error', loaded: 'blog-settings' },
]) {
  test(`${path}: ошибка загрузки профиля гидратируется без расхождений, «Повторить» работает`, async ({
    page,
    request,
  }) => {
    const octet = () => Math.floor(Math.random() * 254) + 1
    await page.setExtraHTTPHeaders({
      'x-fake-account': randomUUID(),
      'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    })
    await page.goto('/auth/sign-in')
    await page.waitForURL((url) => url.pathname === '/')

    let reads = 0
    page.on('request', (sent) => {
      if (new URL(sent.url()).pathname === '/bff/own-profile') reads++
    })
    const rendered = await page.goto(path)
    expect(await rendered!.text()).toContain(`data-testid="${error}"`)
    await waitForHydration(page)
    const message = page.getByTestId(error)
    await expect(message).toBeVisible()
    expect(reads, 'the hydration asks for nothing').toBe(0)

    // Still failing: the error stays and can be tried again.
    const retry = message.getByRole('button', { name: 'Повторить' })
    const failed = page.waitForResponse('**/bff/own-profile')
    await press(retry)
    expect((await failed).status()).toBe(502)
    await expect(retry).toBeVisible()

    const profile = await request.get(`${fakeApi}/api/v1/profiles/me`, {
      headers: { authorization: `Bearer ${token}` },
    })
    expect(profile.ok()).toBe(true)
    const body = await profile.text()
    await page.route('**/bff/own-profile', (route) =>
      route.fulfill({ contentType: 'application/json', body }),
    )
    await press(retry)
    await expect(page.getByTestId(loaded)).toBeVisible()
    await expect(message).toHaveCount(0)
  })
}
