import { axeProblems } from './accessibility'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The showcase of achievements in a personal blog's header (E16-14, ADR-0260) in both profiles against the fake API. It is
// the owner's personal section: the signed-in person is Anna (the fake sign-in), who earned the first post and the first comment; a visitor
// of Boris's blog does not see it and the browser does not ask. The empty state, the loading and the failure with
// «Повторить» come from answering or holding the site's own route. How achievements are given is tested by the backend
// (AchievementWorkersTests, AchievementRulesTests).
async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

test.describe('ачивки в профиле', () => {
  test('владелец видит их в шапке своего блога в порядке правил', async ({ page }) => {
    await signIn(page)
    await page.goto('/u/anna')
    await waitForHydration(page)
    const showcase = page.getByTestId('blog-achievements')
    await expect(showcase.getByRole('heading', { level: 2, name: 'Ачивки' })).toBeVisible()
    const items = showcase.getByTestId('blog-achievement')
    await expect(items).toHaveCount(2)
    await expect(items.nth(0)).toContainText('Первая статья')
    await expect(items.nth(0)).toContainText('Опубликовал первый пост.')
    await expect(items.nth(1)).toContainText('Первый комментарий')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page)).toEqual([])
  })

  test('посетитель чужого блога их не видит и браузер за ними не ходит', async ({ page }) => {
    await signIn(page)
    let asked = 0
    await page.route('**/bff/blog-achievements**', async (route) => {
      asked++
      await route.continue()
    })
    await page.goto('/u/boris')
    await waitForHydration(page)
    await expect(page.getByRole('heading', { level: 1, name: 'Борис' })).toBeVisible()
    await expect(page.getByTestId('blog-achievements')).toHaveCount(0)
    expect(asked).toBe(0)
  })

  test('пусто, пока ачивок нет', async ({ page }) => {
    await signIn(page)
    await page.route('**/bff/blog-achievements**', (route) =>
      route.fulfill({ json: { status: 'found', items: [] } }),
    )
    await page.goto('/u/anna')
    await waitForHydration(page)
    await expect(page.getByTestId('blog-achievements-empty')).toBeVisible()
    await expect(page.getByTestId('blog-achievement')).toHaveCount(0)
  })

  test('загрузка, ошибка и повтор', async ({ page }) => {
    await signIn(page)
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    let fail = true
    await page.route('**/bff/blog-achievements**', async (route) => {
      await held
      if (fail) await route.fulfill({ json: { status: 'error' } })
      else await route.continue()
    })

    await page.goto('/u/anna')
    await waitForHydration(page)
    await expect(page.getByTestId('blog-achievements-loading')).toBeVisible()
    release()
    const error = page.getByTestId('blog-achievements-error')
    await expect(error).toContainText('Не удалось загрузить ачивки.')

    fail = false
    await error.getByRole('button', { name: 'Повторить' }).click()
    await expect(page.getByTestId('blog-achievement')).toHaveCount(2)
  })
})
