import { randomUUID } from 'node:crypto'
import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Редакция» (#183, ADR-0194) in both profiles, against the fake platform (e2e/fake-platform.mjs): the editorial staff
// pins a post on the main feeds by its link and marks another one a material of the platform, finds both in the journal
// and takes them off; a moderator does not get the section at all. That the pinned post leads the site's feeds is the
// site's e2e (frontend/e2e/home-pin.spec.ts) and the backend's (EditorialApiTests).
test('редакция закрепляет пост на главной, отмечает материал и снимает оба', async ({ page }) => {
  const errors = await signInAs(page, 'editor')
  const pinned = randomUUID()
  const marked = randomUUID()
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await nav.getByRole('link', { name: 'Редакция' }).click()
  await expect(page.getByText('Ничего не закреплено.')).toBeVisible()
  await expect(page.getByText('Материалов редакции пока нет.')).toBeVisible()

  const form = page.getByRole('form', { name: 'Материал редакции' })
  await form.getByRole('button', { name: 'Закрепить на главной' }).click()
  await expect(form).toContainText('Вставьте ссылку на пост или его идентификатор.')
  await form.getByLabel('Пост').fill(`https://site.test/u/anna/${pinned}-zagolovok`)
  await form.getByRole('button', { name: 'Закрепить на главной' }).click()
  await expect(page.getByRole('status')).toHaveText('Пост закреплён вверху главной.')
  await expect(page.getByTestId('editorial-pinned')).toHaveAttribute('data-post', pinned)

  await form.getByLabel('Пост').fill(marked)
  await form.getByRole('button', { name: 'Отметить как материал редакции' }).click()
  await expect(page.getByRole('status')).toHaveText('Пост отмечен как материал редакции.')
  await expect(page.getByTestId('editorial-posts').getByRole('listitem')).toHaveCount(1)
  await noSideScroll(page)

  await page.getByTestId('editorial-pinned').getByRole('button', { name: 'Открепить' }).click()
  await expect(page.getByText('Ничего не закреплено.')).toBeVisible()
  await page.getByTestId('editorial-posts').getByRole('button').click()
  await expect(page.getByText('Материалов редакции пока нет.')).toBeVisible()
  expect(errors).toEqual([])
})

test('администратор видит действия редакции в журнале, модератор раздела не видит', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  const post = randomUUID()
  const nav = page.getByRole('navigation', { name: 'Разделы' })
  await nav.getByRole('link', { name: 'Редакция' }).click()
  const form = page.getByRole('form', { name: 'Материал редакции' })
  await form.getByLabel('Пост').fill(post)
  await form.getByRole('button', { name: 'Закрепить на главной' }).click()
  await expect(page.getByRole('status')).toHaveText('Пост закреплён вверху главной.')

  await nav.getByRole('link', { name: 'Журнал' }).click()
  await expect(page.getByTestId('moderation-journal').getByRole('listitem').first()).toContainText(
    'Закреп на главной · применено',
  )
  expect(errors).toEqual([])
})

test('модератор не открывает раздел редакции даже по адресу', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')
  await page.evaluate(() => (window.location.hash = '#editorial'))

  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Редакция' })).toHaveCount(0)
  await expect(page.getByRole('form', { name: 'Материал редакции' })).toHaveCount(0)
  expect(errors).toEqual([])
})
