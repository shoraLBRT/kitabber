import { expect, test } from '@playwright/test'
import { noSideScroll, platform, signInAs } from './session'

// «Проверка» and «Антиспам» (#537, ADR-0175) in both profiles, against the fake platform: a moderator decides the
// review queue but never sees the lists; an admin keeps the lists. Each sign-in has its own queue and lists in the fake.
const nav = (page: import('@playwright/test').Page) => page.getByRole('navigation', { name: 'Разделы' })

test('модератор одобряет, скрывает и удаляет элементы очереди, в том числе с клавиатуры, а антиспама не видит', async ({
  page,
}) => {
  const errors = await signInAs(page, 'moderator')

  await expect(nav(page).getByRole('link', { name: 'Антиспам' })).toHaveCount(0)
  await nav(page).getByRole('link', { name: 'Проверка' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Проверка' })).toBeVisible()
  const list = page.getByTestId('review-list')
  await expect(list.locator('li')).toHaveCount(20)
  await page.getByRole('button', { name: 'Показать ещё' }).click()
  await expect(list.getByRole('button')).toHaveCount(22)
  await expect(page.getByRole('button', { name: 'Показать ещё' })).toHaveCount(0)

  // The held post: its markup stays text, the reason names the list, the author links to the user card.
  await list.getByRole('button', { name: /Лучшее казино/ }).click()
  const item = page.getByTestId('review-item')
  // The whole text (#162) with the author's context; the markup stays text.
  await expect(item.getByTestId('review-text')).toHaveText(
    'Лучшее казино <img src=x onerror="window.__xss=1"> заходите\n\nПолный текст поста до конца.',
  )
  await expect(item.locator('img')).toHaveCount(0)
  await expect(item).toContainText('Стоп-фраза: казино')
  await expect(item.getByTestId('review-author')).toHaveText('Алиса Ромашкина')
  await expect(item.getByTestId('review-tally')).toContainText('одобрено 2, скрыто 0, удалено 1')
  await expect(item.getByRole('link', { name: 'Карточка автора' })).toHaveAttribute(
    'href',
    '#users/0195f3a0-0000-7000-8000-0000000000a1',
  )
  await expect(page.getByTestId('review-keys')).toContainText('D — удалить')
  await noSideScroll(page)

  await item.getByRole('button', { name: 'Удалить' }).click()
  await expect(item).toContainText('пост будет удалён как спам')
  await item.getByRole('button', { name: 'Отмена' }).click()
  await item.getByRole('button', { name: 'Удалить' }).click()
  await item.getByRole('button', { name: 'Да, удалить' }).click()
  await expect(page.getByRole('status')).toHaveText('Пост удалён.')
  await expect(list.locator('li')).toHaveCount(21)
  await expect(list.getByRole('button', { name: /Лучшее казино/ })).toHaveCount(0)

  // The next item opens by itself: a guest comment, which has no author card. It is decided from the keyboard.
  // It is flagged (#540): visible meanwhile, so it is not hidden, and approving it just closes the item.
  await expect(item.getByTestId('review-text')).toHaveText('Гостевой отзыв')
  await expect(item).toContainText('Гость')
  await expect(item).toContainText('Повтор текста у 3 авторов')
  await expect(item.getByTestId('review-flagged')).toContainText('виден читателям')
  await expect(item.getByRole('button', { name: 'Скрыть' })).toHaveCount(0)
  await page.keyboard.press('KeyH')
  await expect(item.getByRole('group', { name: 'Подтверждение' })).toHaveCount(0)
  await page.keyboard.press('KeyA')
  await expect(item).toContainText('Одобрить: комментарий останется опубликованным?')
  await page.keyboard.press('Enter')
  await expect(page.getByRole('status')).toHaveText('Комментарий одобрен.')
  await expect(list.locator('li')).toHaveCount(20)
  await expect(item.getByTestId('review-text')).toHaveText('Подпишитесь на канал 2')
  await page.keyboard.press('KeyH')
  await page.keyboard.press('Enter')
  await expect(page.getByRole('status')).toHaveText('Комментарий скрыт.')
  await expect(list.locator('li')).toHaveCount(19)
  await expect(page.getByTestId('review-stats')).toContainText('решено за 7 дн.: 3')
  await expect(page.getByTestId('review-stats')).toContainText('среднее время решения: 1 ч 5 мин')

  // Forced by the address, «Антиспам» opens nothing: the panel falls back to the first section it may show.
  const asked: string[] = []
  page.on('request', (r) => asked.push(new URL(r.url()).pathname))
  await page.evaluate(() => (window.location.hash = '#antispam'))
  await expect(page.getByRole('heading', { level: 1, name: 'Модерация' })).toBeVisible()
  expect(asked.filter((p) => p.startsWith('/api/v1/moderation/antispam'))).toEqual([])
  const log = await (await page.request.get(`${platform}/__log`)).json()
  expect(log.decisions).toEqual(
    expect.arrayContaining([
      {
        by: '0195f3a0-0000-7000-8000-0000000000a2',
        item: '0195f3a0-0000-7000-8000-0000000d0000',
        decision: 'reject',
      },
      {
        by: '0195f3a0-0000-7000-8000-0000000000a2',
        item: '0195f3a0-0000-7000-8000-0000000d0001',
        decision: 'approve',
      },
      {
        by: '0195f3a0-0000-7000-8000-0000000000a2',
        item: '0195f3a0-0000-7000-8000-0000000d0002',
        decision: 'hide',
      },
    ]),
  )
  expect(errors).toEqual([])
  expect(await page.evaluate(() => (window as { __xss?: number }).__xss)).toBeUndefined()
})

// E15-09 (ADR-0188): the first post of a new account waits in the same queue with its reason.
test('модератор видит пост нового автора на премодерации', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await nav(page).getByRole('link', { name: 'Проверка' }).click()
  await page
    .getByTestId('review-list')
    .getByRole('button', { name: /Первый пост нового автора/ })
    .click()
  const item = page.getByTestId('review-item')
  await expect(item.getByTestId('review-text')).toContainText('Первый пост нового автора')
  await expect(item).toContainText('Первые посты нового автора')
  await expect(item.getByRole('button', { name: 'Одобрить' })).toBeVisible()
  await noSideScroll(page)
  expect(errors).toEqual([])
})

// E15-19 (ADR-0187): an image the classifier held shows the API's copy as a data: address under the panel's policy;
// it has no post and is approved or deleted, never hidden.
test('модератор видит изображение, скрытое классификатором, и одобряет его', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await nav(page).getByRole('link', { name: 'Проверка' }).click()
  await page.getByRole('button', { name: 'Показать ещё' }).click()
  await page
    .getByTestId('review-list')
    .getByRole('button', { name: /Изображение, оценка риска 0,93/ })
    .click()
  const item = page.getByTestId('review-item')
  await expect(item.getByRole('heading', { name: 'Изображение на проверке' })).toBeVisible()
  await expect(item).toContainText('Классификатор изображений')
  await expect(item.getByTestId('review-image')).toHaveAttribute('src', /^data:image\//)
  expect(await item.getByTestId('review-image').evaluate((img: HTMLImageElement) => img.naturalWidth)).toBe(1)
  await expect(item.getByText('Пост', { exact: true })).toHaveCount(0)
  await expect(item.getByRole('button', { name: 'Скрыть' })).toHaveCount(0)
  await page.keyboard.press('KeyH')
  await expect(item.getByRole('group', { name: 'Подтверждение' })).toHaveCount(0)
  await item.getByRole('button', { name: 'Одобрить' }).click()
  await expect(item).toContainText('Одобрить: изображение снова увидят читатели?')
  await item.getByRole('button', { name: 'Да, одобрить' }).click()
  await expect(page.getByRole('status')).toHaveText('Изображение одобрено.')
  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('модератор переходит из очереди в карточку автора', async ({ page }) => {
  const errors = await signInAs(page, 'moderator')

  await nav(page).getByRole('link', { name: 'Проверка' }).click()
  await page
    .getByTestId('review-list')
    .getByRole('button', { name: /Лучшее казино/ })
    .click()
  await page.getByTestId('review-item').getByRole('link', { name: 'Карточка автора' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Пользователи' })).toBeVisible()
  await expect(page.getByTestId('user-card').getByRole('heading', { name: 'Алиса Ромашкина' })).toBeVisible()
  await noSideScroll(page)
  expect(errors).toEqual([])
})

test('администратор ведёт списки антиспама', async ({ page }) => {
  const errors = await signInAs(page, 'admin')

  await nav(page).getByRole('link', { name: 'Антиспам' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Антиспам' })).toBeVisible()
  await expect(page.getByRole('note')).toContainText('служебные данные модерации')

  // Stop phrases: the action, an entry added after a refused one, an entry removed after the confirmation.
  const stop = page.getByTestId('list-stop_word')
  await expect(stop.getByLabel('На проверку')).toBeChecked()
  await stop.getByLabel('Помечать').check()
  await expect(page.getByRole('status')).toHaveText('Совпадения теперь публикуются и уходят на проверку.')
  await stop.getByLabel('Отклонять').check()
  await expect(page.getByRole('status')).toHaveText('Совпадения теперь отклоняются.')
  const input = stop.getByLabel('Новая запись')
  await input.fill('казино')
  await stop.getByRole('button', { name: 'Добавить' }).click()
  await expect(page.getByRole('alert')).toHaveText('Это значение уже в списке.')
  await input.fill('ставки на спорт')
  await stop.getByRole('button', { name: 'Добавить' }).click()
  await expect(page.getByRole('status')).toHaveText('«ставки на спорт» добавлено.')
  await expect(stop.getByTestId('entries')).toContainText('ставки на спорт')
  await stop.getByRole('button', { name: 'Удалить «Казино»' }).click()
  await stop.getByRole('button', { name: 'Да, удалить «Казино»' }).click()
  await expect(page.getByRole('status')).toHaveText('«Казино» удалено.')
  await expect(stop.getByTestId('entries')).not.toContainText('Казино')

  // A domain is checked before it is sent; the built-in shorteners are read-only.
  await page.getByRole('tab', { name: 'Спам-домены' }).click()
  const domains = page.getByTestId('list-spam_domain')
  await domains.getByLabel('Новая запись').fill('не домен')
  await domains.getByRole('button', { name: 'Добавить' }).click()
  await expect(domains.getByText('Домен, например spam.example.')).toBeVisible()
  await page.getByRole('tab', { name: 'Сокращатели' }).click()
  await page.getByText(/Встроенные значения \(2\)/).click()
  await expect(page.getByTestId('built-in')).toContainText('bit.ly')

  // The exceptions have no action.
  await page.getByRole('tab', { name: 'Исключения' }).click()
  await expect(page.getByTestId('list-profanity_allow').getByRole('radio')).toHaveCount(0)
  await noSideScroll(page)

  const log = await (await page.request.get(`${platform}/__log`)).json()
  const admin = '0195f3a0-0000-7000-8000-0000000000a3'
  expect(log.listChanges).toEqual(
    expect.arrayContaining([
      { by: admin, list: 'stop_word', action: 'reject' },
      { by: admin, list: 'stop_word', added: 'ставки на спорт' },
      { by: admin, list: 'stop_word', removed: 'Казино' },
    ]),
  )
  expect(errors).toEqual([])
})
