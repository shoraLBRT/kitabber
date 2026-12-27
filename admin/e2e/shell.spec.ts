import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// The panel's shell: a section with little in it does not stretch the header, and on a phone, where the sections are one
// line that scrolls sideways, the current one stands in sight.
test('шапка не растягивается, а текущий раздел виден в меню', async ({ page }) => {
  await signInAs(page, 'admin')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  const window = page.viewportSize()!
  for (const name of ['Журнал', 'Требования закона', 'Обжалования', 'Метрики']) {
    const link = nav.getByRole('link', { name })
    await link.click()
    await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
    expect((await page.locator('header').first().boundingBox())!.height).toBeLessThan(80)
    const { x, width } = (await link.boundingBox())!
    expect(x).toBeGreaterThanOrEqual(0)
    expect(x + width).toBeLessThanOrEqual(window.width)
  }
  await noSideScroll(page)
})

test('раздел, открытый по ссылке, виден в меню сразу', async ({ page }) => {
  await signInAs(page, 'admin')
  await page.evaluate(() => (location.hash = '#metrics'))
  await expect(page.getByRole('heading', { level: 1, name: 'Метрики' })).toBeVisible()
  await expect(
    page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Метрики' }),
  ).toBeInViewport({ ratio: 1 })
})
