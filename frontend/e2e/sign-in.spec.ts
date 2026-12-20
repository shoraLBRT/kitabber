import { expect, isTouch, passSignInWindow, press, signInLink, test, waitForHydration } from './fixtures'

// Sign-in through OpenID Connect (E18-02, ADR-0018) in both profiles: "Войти" opens the sign-in window over the
// page (#341, ADR-0032), which signs the site in at the provider (here the fake, e2e/fake-oidc-provider.mjs) with PKCE
// S256; the code is exchanged by the Nuxt server, and the browser ends up with one HttpOnly cookie and no token anywhere
// a script could read it. Without JavaScript "Войти" is a link that leads through the provider and back to the page.
const provider = 'http://127.0.0.1:3101'

test.describe('вход', () => {
  test('вход по коду авторизации с PKCE, токены не попадают в браузер', async ({ page, request }) => {
    const start = isTouch() ? '/menu' : '/rating?period=week'
    await page.goto(start)
    await waitForHydration(page)
    // Guest state: "Войти" in the header on the desktop, on the "Меню" screen on the phone.
    const login = signInLink(page)
    await expect(login).toBeVisible()

    await press(login)
    await passSignInWindow(page)

    // Still on the same page, its query included.
    expect(new URL(page.url()).pathname + new URL(page.url()).search).toBe(start)

    // Signed in: the account menu instead of "Войти".
    if (isTouch()) {
      await expect(page.getByTestId('menu-screen').getByRole('link', { name: /Аккаунт/ })).toBeVisible()
      await expect(page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })).toHaveCount(0)
    } else {
      await expect(page.getByRole('button', { name: 'Меню профиля: Аккаунт' })).toBeVisible()
      await expect(page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })).toHaveCount(0)
    }

    // The site asked for a code with PKCE S256.
    const asked = (await (await request.get(`${provider}/__last`)).json()) as Record<string, string>
    expect(asked.response_type).toBe('code')
    expect(asked.code_challenge_method).toBe('S256')
    expect(asked.code_challenge).toMatch(/^[\w-]{43}$/)

    // Nothing a script can read holds a token: no web storage, no readable cookie, nothing in the page.
    const visible = await page.evaluate(() => ({
      storage: JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }),
      cookies: document.cookie,
      html: document.documentElement.outerHTML,
    }))
    for (const text of [visible.storage, visible.cookies, visible.html]) {
      expect(text).not.toMatch(/eyJ[\w-]+\.[\w-]+\./)
      expect(text).not.toContain('access_token')
    }
    expect(visible.cookies).not.toContain('auth.session')
    const session = (await page.context().cookies()).find((cookie) => cookie.name === 'auth.session')
    expect(session?.httpOnly).toBe(true)
    expect(session?.sameSite).toBe('Lax')
  })

  test('закрытое окно оставляет гостя на странице и возвращает фокус на «Войти»', async ({ page }) => {
    const start = isTouch() ? '/menu' : '/'
    await page.goto(start)
    await waitForHydration(page)
    const login = signInLink(page)
    await press(login)
    const dialog = page.getByRole('dialog', { name: 'Вход' })
    await expect(dialog.getByLabel('Почта')).toBeFocused()

    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    await expect(login).toBeFocused()
    expect(new URL(page.url()).pathname).toBe(start)
  })

  test('ошибка входа: обратный вызов без начатого входа не даёт сессии', async ({ request }) => {
    const response = await request.get('/auth/callback?code=forged&state=forged', { maxRedirects: 0 })

    expect(response.status()).toBe(400)
    expect(response.headers()['set-cookie'] ?? '').not.toContain('auth.session')
  })
})

test.describe('вход без JavaScript', () => {
  test.use({ javaScriptEnabled: false })

  test('«Войти» — обычная ссылка, вход возвращает на ту же страницу', async ({ page }) => {
    const start = isTouch() ? '/menu' : '/rating?period=week'
    await page.goto(start)
    const login = signInLink(page)
    await expect(login).toHaveAttribute('href', `/auth/sign-in?returnTo=${encodeURIComponent(start)}`)

    await press(login)
    await expect(login).toHaveCount(0)
    expect(new URL(page.url()).pathname + new URL(page.url()).search).toBe(start)
  })
})
