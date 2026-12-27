import { expect, test } from '@playwright/test'
import { noSideScroll, platform, signInAs } from './session'

// Sign-in to the panel (#160, ADR-0170) in both profiles, against the fake platform (e2e/fake-platform.mjs): the
// authorization code flow with PKCE through the provider's own address, the access gate by the account's rights,
// the shell with the sections those rights open, the sign-out at the provider, and tokens kept in memory only.
test('модератор входит в панель, видит свои разделы и выходит', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await expect(page.getByTestId('account-role')).toHaveText('Модератор платформы')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await expect(nav.getByRole('link')).toHaveText([
    'Модерация',
    'Проверка',
    'Обжалования',
    'Предупреждения',
    'Пользователи',
  ])
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  // The code and the state do not stay in the address bar.
  expect(new URL(page.url()).pathname + new URL(page.url()).search).toBe('/')
  await noSideScroll(page)
  // Nothing of the session is stored: no tokens in the storages or in a cookie of the panel. (Cookies ignore the
  // port, so the fake's own role cookie shows here too; it is not the panel's.)
  const stored = await page.evaluate(() => ({
    local: Object.keys(localStorage),
    session: Object.keys(sessionStorage),
    cookie: document.cookie
      .split('; ')
      .filter((c) => c && !c.startsWith('fake_role='))
      .join('; '),
  }))
  expect(stored).toEqual({ local: [], session: [], cookie: '' })

  const endSession = page.waitForRequest((r) => r.url().startsWith(`${platform}/connect/endsession`))
  const revoke = page.waitForRequest((r) => r.url().endsWith('/connect/revoke'))
  await page.getByRole('button', { name: 'Выйти' }).click()
  expect((await revoke).postData()).toContain('token_type_hint=refresh_token')
  const logout = new URL((await endSession).url()).searchParams
  expect(logout.get('post_logout_redirect_uri')).toBe(new URL('/', page.url()).href)
  expect(logout.get('id_token_hint')).toBeTruthy()
  await expect(page.getByRole('button', { name: 'Войти' })).toBeVisible()
  expect(errors).toEqual([])
})

test('администратор видит все разделы и читает журнал', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await expect(page.getByTestId('account-role')).toHaveText('Администратор')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await expect(nav.getByRole('link')).toHaveText([
    'Модерация',
    'Проверка',
    'Обжалования',
    'Предупреждения',
    'Антиспам',
    'Пользователи',
    'Темы',
    'Справочники',
    'Ачивки',
    'Страницы',
    'Требования закона',
    'Редакция',
    'Журнал',
    'Метрики',
  ])
  await nav.getByRole('link', { name: 'Журнал' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Журнал' })).toBeVisible()
  await expect(page.getByTestId('role-audit').getByRole('listitem')).toContainText(['выдана роль moderator'])
  await expect(page.getByTestId('moderation-journal').getByRole('listitem')).toContainText([
    'Снят с публикации',
  ])
  await noSideScroll(page)

  // The tokens live in memory only: a reload ends the panel's session.
  await page.reload()
  await expect(page.getByRole('button', { name: 'Войти' })).toBeVisible()
  expect(errors).toEqual([])
})

test('обычный пользователь видит «Нет доступа» и не открывает разделы', async ({ page }) => {
  const api: string[] = []
  page.on('request', (r) => {
    if (new URL(r.url()).pathname.startsWith('/api/')) api.push(r.url())
  })
  const errors = await signInAs(page, 'user')

  await expect(page.getByRole('heading', { name: 'Нет доступа' })).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Разделы' })).toHaveCount(0)
  expect(api).toEqual([])
  await noSideScroll(page)
  expect(errors).toEqual([])
})
