import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, test, waitForHydration } from './fixtures'

// The showcase of achievements in a personal blog's header (E16-14, ADR-0260) in both profiles against the fake API:
// Anna earned the first post and the first comment, Boris none yet; the loading and the failure with «Повторить» come
// from holding and failing the site's own route. How achievements are given is tested by the backend
// (AchievementWorkersTests, AchievementRulesTests).
test.describe('ачивки в профиле', () => {
  test('видны в шапке блога в порядке правил', async ({ page }) => {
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

  test('пусто, пока ачивок нет', async ({ page }) => {
    await page.goto('/u/boris')
    await waitForHydration(page)
    await expect(page.getByTestId('blog-achievements-empty')).toBeVisible()
    await expect(page.getByTestId('blog-achievement')).toHaveCount(0)
  })

  test('загрузка, ошибка и повтор', async ({ page }) => {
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
