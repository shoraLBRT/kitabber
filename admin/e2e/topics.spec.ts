import { expect, test } from '@playwright/test'
import { noSideScroll, platform, signInAs } from './session'

// «Темы» and «Справочники» (#168, ADR-0176) in both profiles, against the fake platform: an admin hides, renames,
// gives away and merges a topic and edits the set of reactions; a moderator sees neither section. Each sign-in has its
// own topics and reactions in the fake.
const nav = (page: import('@playwright/test').Page) => page.getByRole('navigation', { name: 'Разделы' })

test('администратор скрывает, переименовывает, передаёт и объединяет тему', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Темы' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Темы' })).toBeVisible()
  const list = page.getByTestId('topic-list')
  await expect(list.getByRole('button')).toHaveCount(3)
  await page.getByLabel('Название или адрес').fill('кино')
  await page.getByRole('button', { name: 'Найти' }).click()
  await expect(list.getByRole('button')).toHaveCount(1)
  await list.getByRole('button', { name: /Кино/ }).click()
  const card = page.getByTestId('topic-card')
  await expect(card).toContainText('владелец: Алиса Ромашкина')

  await card.getByRole('button', { name: 'Скрыть тему' }).click()
  await expect(page.getByRole('status')).toHaveText('Тема скрыта.')
  await expect(list).toContainText('скрыта')

  await card.getByLabel('Название', { exact: true }).fill('Фильмы')
  await card.getByLabel('Адрес', { exact: true }).fill('animals')
  await card.getByRole('button', { name: 'Сохранить' }).click()
  await expect(page.getByRole('alert')).toHaveText('Этот адрес уже занят блогом или темой.')
  await card.getByLabel('Адрес', { exact: true }).fill('films')
  await card.getByRole('button', { name: 'Сохранить' }).click()
  await expect(page.getByRole('status')).toHaveText('Тема переименована. Старый адрес ведёт на новый.')
  await expect(card.getByRole('heading', { name: 'Фильмы' })).toBeVisible()

  await card.getByLabel('Никнейм нового владельца').fill('@boris')
  await card.getByRole('button', { name: 'Передать тему' }).click()
  await expect(card).toContainText('без его согласия')
  await card.getByRole('button', { name: 'Да, передать' }).click()
  await expect(page.getByRole('status')).toHaveText('Тема передана: Борис.')

  // A merge is asked twice and cannot be undone.
  await page.getByLabel('Название или адрес').fill('')
  await page.getByRole('button', { name: 'Найти' }).click()
  await list.getByRole('button', { name: /Котики/ }).click()
  await card.getByLabel('Адрес темы, которая примет эту').fill('/animals')
  await card.getByRole('button', { name: 'Объединить…' }).click()
  const confirm = page.getByTestId('merge-confirm')
  await expect(confirm).toContainText('Объединить «Котики» с «Животные»?')
  await confirm.getByRole('button', { name: 'Да, объединить' }).click()
  await expect(confirm).toContainText('Это нельзя отменить.')
  await confirm.getByRole('button', { name: 'Объединить навсегда' }).click()
  await expect(page.getByRole('status')).toHaveText('«Котики» объединена с «Животные».')
  await expect(page.getByTestId('topic-merged')).toBeVisible()
  await expect(list.getByRole('button')).toHaveCount(2)
  await expect(list).toContainText('подписчиков: 14')
  await noSideScroll(page)

  const log = await (await page.request.get(`${platform}/__log`)).json()
  const admin = '0195f3a0-0000-7000-8000-0000000000a3'
  expect(log.topicChanges).toEqual(
    expect.arrayContaining([
      { by: admin, topic: '0195f3a0-0000-7000-8000-00000000d001', action: 'visibility' },
      { by: admin, topic: '0195f3a0-0000-7000-8000-00000000d001', action: 'name' },
      { by: admin, topic: '0195f3a0-0000-7000-8000-00000000d001', action: 'owner' },
      { by: admin, topic: '0195f3a0-0000-7000-8000-00000000d003', action: 'merge' },
    ]),
  )
  expect(errors).toEqual([])
})

test('администратор меняет справочник реакций', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Справочники' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Справочники' })).toBeVisible()
  const like = page.locator('[data-code="like"]')
  await like.getByLabel('Название').fill('Лайк')
  await like.getByLabel('Место').fill('9')
  await like.getByRole('button', { name: 'Сохранить «like»' }).click()
  await expect(page.getByRole('status')).toHaveText('«Лайк» сохранена.')
  await expect(page.locator('[data-code]').last()).toHaveAttribute('data-code', 'like')
  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('администратор правит стоп-лист названий тем', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Справочники' }).click()
  const list = page.getByTestId('topic-stop-words')
  await expect(list.getByRole('listitem')).toHaveCount(2)
  await list.getByLabel('Новое слово').fill('два слова')
  await list.getByRole('button', { name: 'Добавить' }).click()
  await expect(list).toContainText('Одно слово: от 2 до 32 букв и цифр')
  await list.getByLabel('Новое слово').fill('Ёлка')
  await list.getByRole('button', { name: 'Добавить' }).click()
  await expect(list.getByRole('status')).toHaveText('«елка» добавлено.')
  for (const word of ['admin', 'елка', 'официальн']) {
    await list.getByRole('button', { name: `Удалить «${word}»` }).click()
    await list.getByRole('button', { name: `Да, удалить «${word}»` }).click()
    await expect(list.getByRole('status')).toHaveText(`«${word}» удалено.`)
  }
  await expect(list).toContainText('Список пуст: ограничений нет')
  await noSideScroll(page)

  const log = await (await page.request.get(`${platform}/__log`)).json()
  const by = '0195f3a0-0000-7000-8000-0000000000a3'
  expect(log.topicChanges).toEqual(
    expect.arrayContaining([
      { by, stopWord: 'елка', action: 'add' },
      { by, stopWord: 'admin', action: 'remove' },
    ]),
  )
  expect(errors).toEqual([])
})

test('модератор не видит тем и справочников', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await expect(nav(page).getByRole('link', { name: 'Темы' })).toHaveCount(0)
  await expect(nav(page).getByRole('link', { name: 'Справочники' })).toHaveCount(0)
  // Forced by the address, «Темы» opens nothing: the panel falls back to the first section it may show.
  const asked: string[] = []
  page.on('request', (r) => asked.push(new URL(r.url()).pathname))
  await page.evaluate(() => (window.location.hash = '#topics'))
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  expect(asked.filter((p) => p.startsWith('/api/v1/admin/topics'))).toEqual([])
  expect(errors).toEqual([])
})
