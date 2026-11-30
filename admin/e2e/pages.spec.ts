import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Страницы» (#169, ADR-0178) in both profiles, against the fake platform: an admin saves the text of a static page,
// sees it in the history and takes an earlier revision back; a moderator does not see the section. Each sign-in has
// its own pages in the fake.
const nav = (page: import('@playwright/test').Page) => page.getByRole('navigation', { name: 'Разделы' })

test('администратор правит страницу, и правки остаются в истории', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Страницы' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Страницы' })).toBeVisible()
  const list = page.getByTestId('static-pages')
  await expect(list.getByRole('button')).toHaveCount(4)
  await list.getByRole('button', { name: /Правила рекомендаций/ }).click()
  const form = page.getByTestId('page-form')
  await expect(form).toContainText('сайт показывает заглушку')
  await expect(page.getByText('Правок пока нет.')).toBeVisible()

  await form.getByLabel('Текст').fill('## Как мы рекомендуем\n\nПервая версия.')
  await form.getByRole('button', { name: 'Сохранить' }).click()
  await expect(page.getByRole('status')).toContainText('правка №1')
  await form.getByLabel('Текст').fill('Вторая версия.')
  await form.getByRole('button', { name: 'Сохранить' }).click()
  await expect(page.getByRole('status')).toContainText('правка №2')

  const history = page.getByTestId('page-history')
  await expect(history.getByRole('listitem')).toHaveCount(2)
  await expect(list).toContainText('правка №2')
  await history.getByRole('listitem').nth(1).getByRole('button', { name: 'Взять этот текст' }).click()
  await expect(form.getByLabel('Текст')).toHaveValue('## Как мы рекомендуем\n\nПервая версия.')
  await form.getByRole('button', { name: 'Сохранить' }).click()
  await expect(page.getByRole('status')).toContainText('правка №3')
  await expect(history.getByRole('listitem')).toHaveCount(3)

  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('модератор не видит страниц', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await expect(nav(page).getByRole('link', { name: 'Страницы' })).toHaveCount(0)
  const asked: string[] = []
  page.on('request', (r) => asked.push(new URL(r.url()).pathname))
  await page.evaluate(() => (window.location.hash = '#pages'))
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  expect(asked.filter((p) => p.startsWith('/api/v1/admin/pages'))).toEqual([])
  expect(errors).toEqual([])
})
