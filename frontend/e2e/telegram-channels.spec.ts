import type { APIRequestContext, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The channel wizard (E19-20, #225, FR-TG-1, FR-TG-2) in both profiles against the fake API and its fake gateway: the
// blog settings lead to it; a one-time code, the channel the code was seen in appearing on its own, the confirmation,
// «Что переносим» with its choices (#660: the period, the files, the reposts; #677: the comments) reaching the API, the progress moving on
// its own and the report; a stopped import (the real gateway's «unavailable»)
// and a channel of another blog explained in plain words; the settings of a linked channel (#231) saved and kept. What the API decides is tested there (ChannelLinkApiTests,
// TelegramImportApiTests).

const api = 'http://127.0.0.1:3102'

/** A toast on the screen trips axe in the toaster itself (#658); the checks wait until it is gone. */
const noToasts = (page: Page) =>
  expect(page.getByTestId('toasts-polite').locator('li')).toHaveCount(0, { timeout: 10_000 })

async function asOwnAddress(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const address = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address })
  return address
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** The fake gateway's bot sees the open code posted in a channel. */
const postCode = (request: APIRequestContext, address: string, channel: Record<string, unknown>) =>
  request.post(`${api}/__telegram/seen?client=${address}`, { data: channel })

async function linkChannel(
  page: Page,
  request: APIRequestContext,
  address: string,
  channel: Record<string, unknown>,
) {
  const wizard = page.getByTestId('telegram-channels')
  await press(wizard.getByRole('button', { name: 'Привязать канал' }))
  await expect(wizard.getByTestId('telegram-code')).toHaveText(/^[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}$/)
  await expect(wizard.getByTestId('telegram-waiting')).toHaveText('Ждём код в канале…')
  expect((await postCode(request, address, channel)).status()).toBe(204)
  // No click: the screen asks again on its own.
  await expect(wizard.getByTestId('telegram-seen-channel')).toHaveText(String(channel.title))
  await press(wizard.getByRole('button', { name: 'Да, это мой канал' }))
}

test.describe('каналы Telegram', () => {
  test('мастер: привязка, что переносим, прогресс и итог', async ({ page, request }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/blog')
    await waitForHydration(page)
    await press(page.getByTestId('settings-telegram').getByRole('link', { name: /Каналы Telegram/ }))
    await page.waitForURL((url) => url.pathname === '/settings/telegram')
    await waitForHydration(page)

    const wizard = page.getByTestId('telegram-channels')
    await expect(wizard.getByTestId('telegram-empty')).toHaveText('Каналы ещё не привязаны')
    await linkChannel(page, request, address, {
      channel: '-1001234',
      title: 'Записки',
      url: 'https://t.me/zapiski',
    })

    await expect(wizard.locator('[aria-current="step"]')).toContainText('Что переносим')
    const choose = wizard.getByTestId('channel-import-choose')
    // #660 (ADR-0247): the whole history with files and without reposts unless the author chooses otherwise.
    await expect(choose.getByRole('radio', { name: 'Всю историю канала' })).toBeChecked()
    await expect(choose.getByRole('checkbox', { name: 'Фото, видео, аудио и файлы' })).toBeChecked()
    await expect(choose.getByRole('checkbox', { name: 'Репосты из других каналов' })).not.toBeChecked()
    const comments = choose.getByRole('checkbox', { name: 'Комментарии из группы обсуждения' })
    await expect(comments).toBeChecked()
    await expect(comments).toHaveAccessibleDescription(/пока у канала включены гостевые комментарии/)
    await press(choose.getByRole('radio', { name: 'Начиная с даты' }))
    await choose.getByLabel('Дата, с которой переносить').fill('2025-03-01')
    await press(choose.getByRole('checkbox', { name: 'Фото, видео, аудио и файлы' }))
    await press(choose.getByRole('checkbox', { name: 'Репосты из других каналов' }))
    await press(comments)
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    const started = page.waitForResponse(
      (r) => r.url().endsWith('/bff/telegram-channels/-1001234/import') && r.request().method() === 'POST',
    )
    await press(choose.getByRole('button', { name: 'Начать перенос' }))
    // The choices reach the API through the site's server and are kept on the import.
    const run = await (await started).json()
    expect(run).toMatchObject({ copyMedia: false, includeReposts: true, importComments: false })
    expect(run.since).toBe(await page.evaluate(() => new Date(2025, 2, 1).toISOString()))
    await expect(wizard.getByTestId('channel-import-progress')).toContainText('Переносим канал t.me/zapiski')
    await expect(wizard.getByRole('progressbar')).toBeVisible()
    await expectNoHorizontalScroll(page)

    // The progress moves without a click, to the report.
    const result = wizard.getByTestId('channel-import-result')
    await expect(result).toContainText('Перенос закончен', { timeout: 20_000 })
    await expect(wizard.locator('[aria-current="step"]')).toContainText('Итог')
    await expect(wizard.getByTestId('channel-import-imported')).toHaveText('12')
    await expect(wizard.getByTestId('channel-import-skipped')).toHaveText('2')
    await expect(wizard.getByTestId('channel-import-failed')).toHaveText('1')
    await expect(wizard.getByTestId('channel-import-problems').getByRole('listitem')).toHaveCount(3)
    await expect(result).toContainText('репост из другого канала')
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await press(result.getByRole('button', { name: 'К каналам' }))
    await expect(wizard.getByTestId('telegram-channel')).toContainText('t.me/zapiski')
  })
})

test.describe('каналы Telegram: ссылка на оригинал', () => {
  test('автор скрывает ссылку на оригинал под постами канала (E19-12)', async ({ page, request }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    await linkChannel(page, request, address, {
      channel: '-1002280',
      title: 'Заметки',
      url: 'https://t.me/zametki',
    })
    await expect(page.getByTestId('channel-import-choose')).toBeVisible()
    await page.goto('/settings/telegram')
    await waitForHydration(page)

    const channel = page.getByTestId('telegram-channel')
    const box = channel.getByRole('checkbox', { name: 'Ссылка на оригинал под постами' })
    await expect(box).toBeChecked()
    await expect(channel).toContainText('Пометка «из Telegram» остаётся в любом случае.')
    await press(box)
    await expect(page.getByTestId('toasts-polite')).toContainText('Ссылка на оригинал скрыта')
    await expect(box).not.toBeChecked()
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    // The choice is the server's: it stays after a reload.
    await page.reload()
    await waitForHydration(page)
    await expect(
      page.getByTestId('telegram-channel').getByRole('checkbox', { name: 'Ссылка на оригинал под постами' }),
    ).not.toBeChecked()
  })
})

test.describe('каналы Telegram: настройки', () => {
  test('режим, тема, фильтр и гостевые комментарии канала (E19-16)', async ({ page, request }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    await linkChannel(page, request, address, {
      channel: '-1002316',
      title: 'Грядки',
      url: 'https://t.me/gryadki',
    })
    await expect(page.getByTestId('channel-import-choose')).toBeVisible()
    await page.goto('/settings/telegram')
    await waitForHydration(page)

    const channel = page.getByTestId('telegram-channel')
    const relay = channel.getByLabel('Новые посты канала')
    const topic = channel.getByLabel('Куда переносить')
    const guests = channel.getByRole('checkbox', { name: 'Комментарии из группы обсуждения' })
    // The target model (FR-TG-7, ADR-0249): by confirmation, into the blog, every post, no guest comments.
    await expect(relay).toHaveValue('confirm')
    await expect(topic).toHaveValue('')
    await expect(guests).not.toBeChecked()
    for (const kind of ['Текст', 'Фото', 'Видео', 'Опросы', 'Файлы и аудио'])
      await expect(channel.getByRole('checkbox', { name: kind, exact: true })).toBeChecked()

    await relay.selectOption('auto')
    await expect(channel).toContainText('Новый пост публикуется сам')
    await topic.selectOption({ index: 1 })
    await expect(page.getByTestId('toasts-polite')).toContainText('Настройка сохранена')
    await press(guests)
    await expect(page.getByTestId('toasts-polite')).toContainText('Комментарии из Telegram включены')

    const filter = channel.getByTestId('telegram-filter')
    await filter.getByLabel('Хэштег').fill('два слова')
    await press(filter.getByRole('button', { name: 'Сохранить фильтр' }))
    await expect(filter).toContainText('Хэштег — буквы, цифры и _')
    await filter.getByLabel('Хэштег').fill('#сад')
    await press(filter.getByRole('checkbox', { name: 'Видео' }))
    await filter.getByLabel('Текст не короче, знаков').fill('100')
    await press(filter.getByRole('button', { name: 'Сохранить фильтр' }))
    await expect(page.getByTestId('toasts-polite')).toContainText('Фильтр сохранён')
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    // Every choice is the server's: it stays after a reload.
    await page.reload()
    await waitForHydration(page)
    const again = page.getByTestId('telegram-channel')
    await expect(again.getByLabel('Новые посты канала')).toHaveValue('auto')
    await expect(again.getByLabel('Куда переносить')).not.toHaveValue('')
    await expect(again.getByRole('checkbox', { name: 'Комментарии из группы обсуждения' })).toBeChecked()
    await expect(again.getByLabel('Хэштег')).toHaveValue('#сад')
    await expect(again.getByRole('checkbox', { name: 'Видео' })).not.toBeChecked()
    await expect(again.getByLabel('Текст не короче, знаков')).toHaveValue('100')
  })

  test('комментарии из группы обсуждения переносятся с историей, а отказ объяснён (#677)', async ({
    page,
    request,
  }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    await linkChannel(page, request, address, {
      channel: '-1002317',
      title: 'Беседка',
      url: 'https://t.me/besedka',
    })
    await expect(page.getByTestId('channel-import-choose')).toBeVisible()
    await page.goto('/settings/telegram')
    await waitForHydration(page)

    // Comments are taken only while the channel's guest comments are on.
    const wizard = page.getByTestId('telegram-channels')
    await press(
      wizard
        .getByTestId('telegram-channel')
        .getByRole('checkbox', { name: 'Комментарии из группы обсуждения' }),
    )
    await expect(page.getByTestId('toasts-polite')).toContainText('Комментарии из Telegram включены')
    await press(wizard.getByTestId('telegram-import'))
    const choose = wizard.getByTestId('channel-import-choose')
    await expect(choose.getByRole('checkbox', { name: 'Комментарии из группы обсуждения' })).toBeChecked()

    const started = page.waitForResponse(
      (r) => r.url().endsWith('/bff/telegram-channels/-1002317/import') && r.request().method() === 'POST',
    )
    await press(choose.getByRole('button', { name: 'Начать перенос' }))
    expect(await (await started).json()).toMatchObject({ importComments: true })

    // The real gateway cannot read the comments yet: the posts come, the report says so in plain words.
    const result = wizard.getByTestId('channel-import-result')
    await expect(result).toContainText('Перенос закончен', { timeout: 20_000 })
    await expect(wizard.getByTestId('channel-import-comments-failure')).toHaveText(
      'Комментарии не прочитаны: платформа пока не умеет читать историю комментариев в Telegram.',
    )
    await expect(wizard.getByTestId('channel-import-imported')).toHaveText('12')
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])
  })
})

test.describe('каналы Telegram: отказы', () => {
  // The channel of another blog is a 409 of the confirmation, which the browser logs.
  test.use({ missingResources: ['/bff/telegram-channels/confirm'] })

  test('остановленный перенос и чужой канал объяснены по-человечески', async ({ page, request }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    const wizard = page.getByTestId('telegram-channels')

    // A channel already linked to another blog.
    await linkChannel(page, request, address, { channel: '-1009', title: 'Чужой', url: null })
    await expect(wizard.getByTestId('telegram-failure')).toContainText('уже привязан к другому блогу')
    await press(wizard.getByRole('button', { name: 'Отмена' }))

    // The real gateway cannot read history yet: the import stops and says why.
    await linkChannel(page, request, address, {
      channel: '-1005678',
      title: 'Дневник',
      url: 'https://t.me/dnevnik',
      unavailable: true,
    })
    await press(wizard.getByRole('button', { name: 'Начать перенос' }))
    const result = wizard.getByTestId('channel-import-result')
    await expect(result).toContainText('Перенос остановлен', { timeout: 20_000 })
    await expect(wizard.getByTestId('channel-import-stop')).toContainText(
      'Платформа пока не умеет читать историю каналов Telegram',
    )
    await expect(result.getByRole('button', { name: 'Продолжить перенос' })).toBeVisible()
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])
  })
})

test.describe('каналы Telegram: файл экспорта', () => {
  // The export of another channel is a 422 of the upload, which the browser logs.
  test.use({ missingResources: ['/import/archive'] })

  test('историю переносят из файла экспорта, когда платформа не читает Telegram (E19-08)', async ({
    page,
    request,
  }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    const wizard = page.getByTestId('telegram-channels')
    await linkChannel(page, request, address, {
      channel: '-1005679',
      title: 'Огород',
      url: 'https://t.me/ogorod',
      unavailable: true,
    })
    await press(wizard.getByRole('button', { name: 'Начать перенос' }))
    await expect(wizard.getByTestId('channel-import-result')).toContainText('Перенос остановлен', {
      timeout: 20_000,
    })

    // The stopped import offers the export; the file is chosen on the same «Что переносим».
    await press(wizard.getByRole('button', { name: 'Перенести из файла экспорта' }))
    const choose = wizard.getByTestId('channel-import-choose')
    await expect(choose.getByLabel('Из файла экспорта Telegram Desktop')).toBeChecked()
    const file = choose.getByLabel('Архив экспорта (ZIP)')
    await file.setInputFiles({ name: 'other.zip', mimeType: 'application/zip', buffer: Buffer.from('PK') })
    await press(choose.getByRole('button', { name: 'Начать перенос' }))
    await expect(choose.getByTestId('channel-import-archive-error')).toContainText(
      'Архив выгружен из другого канала',
    )
    await expectNoHorizontalScroll(page)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await file.setInputFiles({
      name: 'ChatExport.zip',
      mimeType: 'application/zip',
      buffer: Buffer.from('PK'),
    })
    await press(choose.getByRole('button', { name: 'Начать перенос' }))
    await expect(wizard.getByTestId('channel-import-result')).toContainText('Перенос закончен', {
      timeout: 30_000,
    })
    await expect(wizard.getByTestId('channel-import-imported')).toHaveText('12')
  })
})

test.describe('каналы Telegram: отвязка', () => {
  test('автор отвязывает канал и выбирает скрыть перенесённые посты (E19-18)', async ({ page, request }) => {
    const address = await asOwnAddress(page)
    await signIn(page)
    await page.goto('/settings/telegram')
    await waitForHydration(page)
    await linkChannel(page, request, address, {
      channel: '-1002290',
      title: 'Огород',
      url: 'https://t.me/ogorod',
    })
    await expect(page.getByTestId('channel-import-choose')).toBeVisible()
    await page.goto('/settings/telegram')
    await waitForHydration(page)

    const channel = page.getByTestId('telegram-channel')
    await press(channel.getByTestId('telegram-unlink'))
    const confirm = channel.getByTestId('telegram-unlink-confirm')
    const keep = confirm.getByRole('radio', { name: 'Оставить в блоге' })
    const hide = confirm.getByRole('radio', { name: /Скрыть — вернуть в черновики/ })
    await expect(keep).toBeChecked()
    await expect(confirm).toContainText('Комментарии из Telegram под постами канала удаляются в любом случае')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await press(hide)
    await expect(hide).toBeChecked()
    const unlinked = page.waitForRequest(
      (sent) =>
        sent.method() === 'DELETE' && sent.url().includes('/bff/telegram-channels/-1002290?posts=hide'),
    )
    await press(confirm.getByTestId('telegram-unlink-yes'))
    await unlinked
    await expect(page.getByTestId('toasts-polite')).toContainText('Канал отвязан')
    await expect(page.getByTestId('telegram-channel')).toHaveCount(0)
    await noToasts(page)
    expect(await axeProblems(page), 'axe').toEqual([])
  })
})
