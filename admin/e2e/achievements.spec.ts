import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Ачивки» (#686, ADR-0260) in both profiles, against the fake platform: an admin changes a threshold, turns a rule
// off and adds one; a moderator does not see the section. Each sign-in has its own rules in the fake.
const nav = (page: import('@playwright/test').Page) => page.getByRole('navigation', { name: 'Разделы' })

test('администратор меняет, выключает и добавляет ачивку', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Ачивки' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Ачивки' })).toBeVisible()
  const series = page.locator('[data-key="posts-10"]')
  await series.getByLabel('Порог').fill('20')
  await series.getByLabel('Описание').fill('Опубликовал 20 постов.')
  await series.getByLabel('Выдавать').uncheck()
  await series.getByRole('button', { name: 'Сохранить «posts-10»' }).click()
  await expect(page.getByRole('status')).toHaveText('Ачивка «Серия публикаций» сохранена.')
  await expect(series).toContainText('выключена')

  const form = page.getByTestId('achievement-new')
  await form.getByLabel(/^Ключ/).fill('posts-10')
  await form.getByLabel(/^Что считать/).selectOption('Написанные комментарии')
  await form.getByLabel('Название').fill('Десять комментариев')
  await form.getByLabel('Описание').fill('Написал 10 комментариев.')
  await form.getByLabel('Порог').fill('10')
  await form.getByLabel('Место').fill('45')
  await form.getByRole('button', { name: 'Добавить' }).click()
  await expect(form).toContainText('Ачивка с таким ключом уже есть.')
  await form.getByLabel(/^Ключ/).fill('comments-10')
  await form.getByRole('button', { name: 'Добавить' }).click()
  await expect(page.getByRole('status')).toHaveText('Ачивка «Десять комментариев» добавлена.')
  await expect(page.locator('[data-key]').last()).toHaveAttribute('data-key', 'comments-10')
  await noSideScroll(page)

  // The rules come from the server again after another section.
  await nav(page).getByRole('link', { name: 'Справочники' }).click()
  await nav(page).getByRole('link', { name: 'Ачивки' }).click()
  await expect(series.getByLabel('Порог')).toHaveValue('20')
  await expect(page.locator('[data-key]')).toHaveCount(3)
  // The refused key is the browser's own line about a 409, nothing else.
  expect(errors.filter((e) => !e.includes('409'))).toEqual([])
})

test('модератор не видит ачивок', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await expect(nav(page).getByRole('link', { name: 'Ачивки' })).toHaveCount(0)
  const asked: string[] = []
  page.on('request', (r) => asked.push(new URL(r.url()).pathname))
  await page.evaluate(() => (window.location.hash = '#achievements'))
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  expect(asked.filter((p) => p.startsWith('/api/v1/admin/achievements'))).toEqual([])
  expect(errors).toEqual([])
})
