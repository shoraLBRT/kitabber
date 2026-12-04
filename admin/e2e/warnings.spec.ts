import { randomUUID } from 'node:crypto'
import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Предупреждения» (#187, ADR-0198) in both profiles, against the fake platform (e2e/fake-platform.mjs): a platform
// moderator puts a warning with an explanation over a post by its link, changes its text, finds it in the journal of an
// admin and takes it off; a plain user gets no section. That the site shows the warning above the post is the site's
// e2e (frontend/e2e/moderation-warning.spec.ts) and the backend's (WarningApiTests).
test('модератор ставит предупреждение на пост, меняет пояснение и снимает его', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')
  const post = randomUUID()
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await nav.getByRole('link', { name: 'Предупреждения' }).click()
  await expect(page.getByText('Предупреждений нет.')).toBeVisible()

  const form = page.getByRole('form', { name: 'Предупреждение от модерации' })
  await form.getByRole('button', { name: 'Поставить предупреждение' }).click()
  await expect(form).toContainText('Вставьте ссылку на пост или его идентификатор.')
  await expect(form).toContainText('Напишите пояснение.')
  await form.getByLabel('Пост').fill(`https://site.test/u/anna/${post}-zagolovok`)
  await form.getByLabel('Пояснение для читателей').fill('Факты не подтверждены.')
  await form.getByRole('button', { name: 'Поставить предупреждение' }).click()
  await expect(page.getByRole('status')).toHaveText('Предупреждение поставлено.')
  const entries = page.getByTestId('warned-posts').getByRole('listitem')
  await expect(entries).toHaveCount(1)
  await expect(entries.getByTestId('warned-text')).toHaveText('Факты не подтверждены.')
  await noSideScroll(page)

  await form.getByLabel('Пост').fill(post)
  await form.getByLabel('Пояснение для читателей').fill('Заголовок вводит в заблуждение.')
  await form.getByRole('button', { name: 'Поставить предупреждение' }).click()
  await expect(entries).toHaveCount(1)
  await expect(entries.getByTestId('warned-text')).toHaveText('Заголовок вводит в заблуждение.')

  await entries.getByRole('button', { name: /Снять предупреждение/ }).click()
  await expect(page.getByRole('status')).toHaveText('Предупреждение снято.')
  await expect(page.getByText('Предупреждений нет.')).toBeVisible()
  expect(errors).toEqual([])
})

test('администратор видит предупреждение в журнале, удалённый пост не предупреждают', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await nav.getByRole('link', { name: 'Предупреждения' }).click()
  const form = page.getByRole('form', { name: 'Предупреждение от модерации' })
  await form.getByLabel('Пояснение для читателей').fill('Пояснение.')
  await form.getByLabel('Пост').fill('0195f3a0-0000-7000-8000-0000000' + '0dead')
  await form.getByRole('button', { name: 'Поставить предупреждение' }).click()
  await expect(page.getByRole('alert')).toHaveText('Пост удалён.')

  await form.getByLabel('Пост').fill(randomUUID())
  await form.getByRole('button', { name: 'Поставить предупреждение' }).click()
  await expect(page.getByRole('status')).toHaveText('Предупреждение поставлено.')
  await nav.getByRole('link', { name: 'Журнал' }).click()
  const line = page.getByTestId('moderation-journal').getByRole('listitem').first()
  await expect(line).toContainText('Предупреждение от модерации · применено')
  await expect(line).toContainText('Пояснение.')
  expect(errors).toEqual([])
})

test('пользователь без прав не открывает раздел предупреждений даже по адресу', async ({ page }) => {
  const errors = await signInAs(page, 'user')
  await page.evaluate(() => (window.location.hash = '#warnings'))
  await expect(page.getByRole('link', { name: 'Предупреждения' })).toHaveCount(0)
  await expect(page.getByRole('form', { name: 'Предупреждение от модерации' })).toHaveCount(0)
  expect(errors).toEqual([])
})
