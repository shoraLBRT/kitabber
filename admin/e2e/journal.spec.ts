import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Журнал» (#177, ADR-0189) in both profiles, against the fake platform (e2e/fake-platform.mjs): an admin reads the
// moderators' journal page by page, filters it by action and by who acted; a moderator does not get it at all.
test('администратор листает журнал модерации и фильтрует его', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Журнал' }).click()

  const lines = page.getByTestId('moderation-journal').getByRole('listitem')
  await expect(lines).toHaveCount(50)
  await expect(lines.first()).toContainText('Бан · снято')
  await expect(lines.nth(1)).toContainText('пост 0195f3a0')
  await expect(lines.nth(1)).toContainText('причина: Спам и обман')
  await page.getByRole('button', { name: 'Ещё' }).click()
  await expect(lines).toHaveCount(60)
  await expect(page.getByRole('button', { name: 'Ещё' })).toHaveCount(0)
  await noSideScroll(page)

  const filters = page.getByRole('form', { name: 'Фильтры журнала' })
  await filters.getByLabel('Действие', { exact: true }).selectOption({ label: 'снято' })
  await filters.getByRole('button', { name: 'Показать' }).click()
  await expect(lines).toHaveCount(1)
  await expect(lines).toContainText('Бан · снято')

  // The actor of a line filters the journal to their actions only.
  await filters.getByRole('button', { name: 'Сбросить' }).click()
  await expect(lines).toHaveCount(50)
  await lines
    .nth(1)
    .getByRole('button', { name: /^Только действия/ })
    .click()
  await expect(filters.getByLabel('Кто действовал')).toHaveValue('0195f3a0-0000-7000-8000-0000000000a2')
  await page.getByRole('button', { name: 'Ещё' }).click()
  await expect(lines).toHaveCount(59)

  // A wrong actor is caught before the API.
  await filters.getByLabel('Кто действовал').fill('не id')
  await filters.getByRole('button', { name: 'Показать' }).click()
  await expect(page.getByRole('alert')).toContainText('идентификатор')
  expect(errors).toEqual([])
})

test('модератор не открывает журнал даже по адресу', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')
  await page.evaluate(() => (window.location.hash = '#journal'))

  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  await expect(page.getByRole('heading', { level: 1, name: 'Журнал' })).toHaveCount(0)
  await expect(page.getByTestId('moderation-journal')).toHaveCount(0)
  expect(errors).toEqual([])
})
