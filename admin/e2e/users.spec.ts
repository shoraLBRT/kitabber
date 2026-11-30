import { expect, test } from '@playwright/test'
import { noSideScroll, platform, signInAs } from './session'

// «Пользователи» (#167, ADR-0174) in both profiles, against the fake platform: the search and the user card with the
// history of sanctions; the role controls and the personal data are an admin's only, and the personal data opens only
// with a reason, which the platform journals.
test('модератор находит пользователя и видит карточку без ролей и персональных данных', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Пользователи' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Пользователи' })).toBeVisible()
  await page.getByLabel('Ник, имя, id или почта').fill('@ali')
  await page.getByRole('button', { name: 'Найти' }).click()
  await page
    .getByTestId('users-list')
    .getByRole('button', { name: /Алиса Ромашкина/ })
    .click()

  const card = page.getByTestId('user-card')
  await expect(card.getByRole('heading', { name: 'Алиса Ромашкина' })).toBeVisible()
  await expect(card.getByRole('button', { name: 'Показать персональные данные' })).toHaveCount(0)
  await card.getByRole('tab', { name: 'Санкции' }).click()
  await expect(card.getByTestId('card-sanctions')).toContainText('«Реклама»')
  await card.getByRole('tab', { name: 'Роли' }).click()
  await expect(card.getByText('Роли назначает только администратор.')).toBeVisible()
  await expect(card.getByRole('button', { name: 'Выдать роль' })).toHaveCount(0)
  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('администратор выдаёт роль и открывает персональные данные с причиной', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Пользователи' }).click()
  await page
    .getByTestId('users-list')
    .getByRole('button', { name: /Алиса Ромашкина/ })
    .click()
  const card = page.getByTestId('user-card')
  await expect(card.getByText('alice@example.com')).toHaveCount(0)

  await card.getByRole('button', { name: 'Показать персональные данные' }).click()
  const show = card.getByRole('button', { name: 'Показать', exact: true })
  await expect(show).toBeDisabled()
  const reason = `Запрос правообладателя ${test.info().project.name}`
  await card.getByLabel('Зачем они нужны (запишется в журнал)').fill(reason)
  await show.click()
  await expect(card.getByTestId('private-data')).toContainText('alice@example.com')
  await expect(card.getByRole('status')).toHaveText('Просмотр записан в журнал.')

  await card.getByRole('tab', { name: 'Роли' }).click()
  await card
    .getByRole('listitem')
    .filter({ hasText: 'Редакция' })
    .getByRole('button', { name: 'Выдать роль' })
    .click()
  await expect(card.getByRole('status')).toHaveText('Роль «Редакция» выдана.')
  await noSideScroll(page)

  const log = await (await page.request.get(`${platform}/__log`)).json()
  expect(log.privateViews).toContainEqual({
    by: '0195f3a0-0000-7000-8000-0000000000a3',
    account: '0195f3a0-0000-7000-8000-0000000000a1',
    reason,
  })
  expect(log.roleChanges).toContainEqual({
    method: 'PUT',
    role: 'editor',
    account: '0195f3a0-0000-7000-8000-0000000000a1',
  })
  expect(errors).toEqual([])
})
