import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Метрики» (#188, ADR-0199) in both profiles, against the fake platform (e2e/fake-platform.mjs), whose numbers of a
// day follow from its date: an admin sees the last 30 days, switches to 7 days, picks the dates of a period and gets a
// reversed one refused; a moderator has no such section. That the numbers are counted from the modules' data is the
// backend's (PlatformMetricsApiTests).
test('администратор смотрит сводку метрик и выбирает период', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await nav.getByRole('link', { name: 'Метрики' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Метрики' })).toBeVisible()

  const days = page.getByTestId('metrics-days').locator('tbody tr')
  await expect(days).toHaveCount(30)
  await expect(page.getByRole('button', { name: '30 дней' })).toHaveAttribute('aria-pressed', 'true')
  await noSideScroll(page)

  await page.getByRole('button', { name: '7 дней' }).click()
  await expect(days).toHaveCount(7)

  // 1–3 November 2026: registrations 1+2+3, posts 1+2+3, queued 1+2+0, decided 1+0+1.
  const period = page.getByRole('form', { name: 'Свой период' })
  await period.getByLabel('С').fill('2026-11-01')
  await period.getByLabel('По').fill('2026-11-03')
  await period.getByRole('button', { name: 'Показать' }).click()
  await expect(days).toHaveCount(3)
  await expect(page.getByTestId('metric-registrations')).toHaveText('6')
  await expect(page.getByTestId('metric-posts')).toHaveText('6')
  await expect(page.getByTestId('metric-queued')).toHaveText('3')
  await expect(page.getByTestId('metric-decided')).toHaveText('2')
  await expect(page.getByTestId('metric-reaction')).toHaveText('1 ч 30 мин')
  await expect(page.getByTestId('metric-median')).toHaveText('медиана 1 ч')
  await expect(page.getByRole('button', { name: '7 дней' })).toHaveAttribute('aria-pressed', 'false')

  await period.getByLabel('С').fill('2026-11-05')
  await period.getByRole('button', { name: 'Показать' }).click()
  await expect(page.getByRole('alert')).toHaveText('Начало периода позже его конца.')
  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('модератор не видит сводку метрик', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await expect(nav.getByRole('link', { name: 'Метрики' })).toHaveCount(0)
  await page.goto('/#metrics')
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  expect(errors).toEqual([])
})

// The funnels below the metrics (E17-09, ADR-0268): the same period, the attempts of every step and their share of the
// first one; a period without steps says so. That the steps are counted from the analytics database is the backend's
// (FunnelApiTests).
test('администратор видит воронки регистрации и публикации за тот же период', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Метрики' }).click()

  const funnels = page.getByTestId('funnels')
  await expect(funnels.getByRole('heading', { name: 'Воронки' })).toBeVisible()
  const signup = funnels.getByRole('table', { name: 'Регистрация' })
  await expect(signup.locator('tbody tr')).toHaveCount(4)
  await expect(signup.getByRole('row', { name: /Подтвердили почту/ })).toContainText('40 %')
  const publishing = funnels.getByRole('table', { name: 'Публикация' })
  await expect(publishing.getByRole('row', { name: /Опубликовали пост/ })).toContainText('25 %')
  await noSideScroll(page)

  const period = page.getByRole('form', { name: 'Свой период' })
  await period.getByLabel('С').fill('2025-11-01')
  await period.getByLabel('По').fill('2025-11-03')
  await period.getByRole('button', { name: 'Показать' }).click()
  await expect(funnels.getByTestId('funnels-empty')).toHaveText('За период шагов воронок нет.')
  await noSideScroll(page)
  expect(errors).toEqual([])
})
