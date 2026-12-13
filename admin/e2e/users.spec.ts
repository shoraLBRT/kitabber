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
  await expect(card.getByTestId('private-sign-ins')).toContainText(
    'вход по паролю · неудачно · сеть 203.0.113.7',
  )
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

// The mark of authenticity of the blog (#242, ADR-0259): an admin puts it with the grounds, the platform journals it;
// a moderator sees the mark but no control.
test('администратор ставит и снимает отметку подлинности с основанием', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Пользователи' }).click()
  await page
    .getByTestId('users-list')
    .getByRole('button', { name: /Алиса Ромашкина/ })
    .click()
  const card = page.getByTestId('user-card')
  await expect(card.getByTestId('card-verification')).toHaveText('Отметки нет.')

  const grounds = `Сайт издательства ${test.info().project.name}`
  await card.getByLabel('Основание (запишется в журнал)').fill(grounds)
  await card.getByRole('button', { name: 'Поставить отметку' }).click()
  await expect(card.getByRole('status')).toHaveText('Отметка подлинности поставлена.')
  await expect(card.getByTestId('card-verification')).toHaveText('Блог отмечен как подлинный.')
  await card.getByRole('button', { name: 'Снять отметку' }).click()
  await expect(card.getByRole('status')).toHaveText('Отметка подлинности снята.')
  await expect(card.getByRole('button', { name: 'Поставить отметку' })).toBeVisible()
  await noSideScroll(page)

  const log = await (await page.request.get(`${platform}/__log`)).json()
  expect(log.verifications).toContainEqual({
    by: '0195f3a0-0000-7000-8000-0000000000a3',
    blog: '0195f3a0-0000-7000-8000-0000000000a1',
    verified: true,
    note: grounds,
  })
  expect(errors).toEqual([])
})

test('модератор не видит управления отметкой подлинности', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Пользователи' }).click()
  await page
    .getByTestId('users-list')
    .getByRole('button', { name: /Алиса Ромашкина/ })
    .click()
  const card = page.getByTestId('user-card')
  await expect(card.getByTestId('card-verification')).toHaveText('Отметки нет.')
  await expect(card.getByRole('button', { name: 'Поставить отметку' })).toHaveCount(0)
  expect(errors).toEqual([])
})
