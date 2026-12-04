import { randomUUID } from 'node:crypto'
import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Требования закона» (#179, ADR-0191) in both profiles, against the fake platform (e2e/fake-platform.mjs): an admin
// blocks a post by its link with the ground of the request, finds the ground in the journal and lifts the block; a
// moderator does not get the section at all. That the post then answers 451 on the site is the site's e2e
// (frontend/e2e/legal-block.spec.ts) and the backend's (LegalBlockApiTests).
test('администратор скрывает пост по требованию, видит основание в журнале и снимает блокировку', async ({
  page,
}) => {
  const errors = await signInAs(page, 'admin')
  const post = randomUUID()
  await page
    .getByRole('navigation', { name: 'Разделы' })
    .getByRole('link', { name: 'Требования закона' })
    .click()
  await expect(page.getByText('Скрытых постов нет.')).toBeVisible()

  const form = page.getByRole('form', { name: 'Скрыть пост по требованию' })
  await form.getByRole('button', { name: 'Скрыть пост' }).click()
  await expect(form).toContainText('Укажите, кто требует.')
  await form.getByLabel('Пост').fill(`https://kitabber.test/u/anna/${post}-zagolovok`)
  await form.getByLabel('Кто требует').fill('Роскомнадзор')
  await form.getByLabel('Документ').fill('Требование № 123-45 от 01.12.2026')
  await form.getByRole('button', { name: 'Скрыть пост' }).click()
  await expect(page.getByRole('status')).toContainText('основание записано в журнал')
  const blocks = page.getByTestId('legal-blocks').getByRole('listitem')
  await expect(blocks).toHaveCount(1)
  await expect(blocks.first()).toContainText('Роскомнадзор · Требование № 123-45 от 01.12.2026')
  await noSideScroll(page)

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Журнал' }).click()
  const line = page.getByTestId('moderation-journal').getByRole('listitem').first()
  await expect(line).toContainText('Скрытие по требованию закона · применено')
  await expect(line).toContainText('основание: Роскомнадзор · Требование № 123-45 от 01.12.2026')

  await page
    .getByRole('navigation', { name: 'Разделы' })
    .getByRole('link', { name: 'Требования закона' })
    .click()
  await page.getByRole('button', { name: `Снять блокировку поста ${post.slice(0, 8)}` }).click()
  await expect(page.getByRole('status')).toContainText('Блокировка снята')
  await expect(page.getByText('Скрытых постов нет.')).toBeVisible()
  expect(errors).toEqual([])
})

test('модератор не открывает требования закона даже по адресу', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')
  await page.evaluate(() => (window.location.hash = '#legal'))

  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Требования закона' })).toHaveCount(0)
  await expect(page.getByRole('form', { name: 'Скрыть пост по требованию' })).toHaveCount(0)
  expect(errors).toEqual([])
})
