// Acceptance of #225 (FR-TG-2, ADR-0241), the import steps of the channel wizard: «Что переносим» before the first run,
// the progress while the import runs — asked again every `pollMs`, so it moves on its own — and the report at the end;
// a stopped import is explained in plain words («unavailable» of the real gateway among them) and goes on from where it
// stopped with its own choices; the choices of #660 (ADR-0247) — the period, the files, the reposts — and of #677
// (ADR-0255) — the comments of the discussion group, with the report's line when they could not be read; loading and
// failure states.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { channelArchiveForm } from '../../api/telegram-channels'
import ChannelImport from '../../components/telegram/ChannelImport.vue'
import { fakeChannels, importOf, linked } from './fake-channels'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => vi.useFakeTimers())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.useRealTimers()
})

function open(fake: ReturnType<typeof fakeChannels>) {
  wrapper = mount(ChannelImport, {
    props: { api: fake.api, channel: '-1001', name: 't.me/zapiski', pollMs: 1000 },
  })
  return wrapper
}

const testId = (id: string) => wrapper!.find(`[data-testid="${id}"]`)

describe('ChannelImport', () => {
  it('shows a skeleton until the import is read', () => {
    open(fakeChannels({ channels: [linked()] }))
    expect(testId('channel-import-loading').attributes('aria-busy')).toBe('true')
  })

  it('tells what moves and what stays before the first run', async () => {
    open(fakeChannels({ channels: [linked()] }))
    await flushPromises()
    const choose = testId('channel-import-choose')
    expect(choose.text()).toContain('Перенос истории канала t.me/zapiski')
    expect(choose.text()).toContain('с исходными датами')
    expect(choose.text()).toContain('не попадают в «Свежее»')
    expect(choose.text()).toContain('Пост с кодом привязки')
    expect(wrapper!.emitted('phase')!.at(-1)).toEqual(['choose'])
  })

  it('offers the period, the files, the reposts and the comments, the whole history with files and comments first', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    expect((testId('channel-import-all').element as HTMLInputElement).checked).toBe(true)
    expect((testId('channel-import-media').element as HTMLInputElement).checked).toBe(true)
    expect((testId('channel-import-reposts').element as HTMLInputElement).checked).toBe(false)
    expect((testId('channel-import-comments').element as HTMLInputElement).checked).toBe(true)
    expect(testId('channel-import-choose').text()).toContain('пока у канала включены гостевые комментарии')
    expect(testId('channel-import-since').exists()).toBe(false)

    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(fake.api.startImport).toHaveBeenCalledWith('-1001', {
      since: null,
      copyMedia: true,
      includeReposts: false,
      importComments: true,
    })
  })

  it('sends the chosen date as the local midnight, without files and comments and with reposts', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    await testId('channel-import-from-date').setValue(true)
    await testId('channel-import-media').setValue(false)
    await testId('channel-import-reposts').setValue(true)
    await testId('channel-import-comments').setValue(false)

    // No date yet: said next to the field, nothing is sent.
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(testId('channel-import-since-error').text()).toContain('Укажите дату')
    expect(testId('channel-import-since').attributes('aria-invalid')).toBe('true')
    expect(fake.api.startImport).not.toHaveBeenCalled()

    await testId('channel-import-since').setValue('2025-03-01')
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(fake.api.startImport).toHaveBeenCalledWith('-1001', {
      since: new Date(2025, 2, 1).toISOString(),
      copyMedia: false,
      includeReposts: true,
      importComments: false,
    })
    expect(testId('channel-import-progress').exists()).toBe(true)
  })

  it('repeats the choices of a finished import when it is carried again', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    const since = new Date(2025, 2, 1).toISOString()
    fake.state.imports.set(
      '-1001',
      importOf('-1001', {
        status: 'finished',
        progress: 100,
        since,
        copyMedia: false,
        includeReposts: true,
        importComments: false,
      }),
    )
    open(fake)
    await flushPromises()
    await testId('channel-import-again').trigger('click')
    await flushPromises()
    expect(fake.api.startImport).toHaveBeenCalledWith('-1001', {
      since,
      copyMedia: false,
      includeReposts: true,
      importComments: false,
    })
  })

  it('says in plain words when the comments could not be read, and nothing when they were', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set(
      '-1001',
      importOf('-1001', { status: 'finished', progress: 100, commentsFailure: 'unavailable' }),
    )
    open(fake)
    await flushPromises()
    expect(testId('channel-import-comments-failure').text()).toBe(
      'Комментарии не прочитаны: платформа пока не умеет читать историю комментариев в Telegram.',
    )
    wrapper!.unmount()

    fake.state.imports.set(
      '-1001',
      importOf('-1001', { status: 'finished', progress: 100, commentsFailure: 'no_access' }),
    )
    open(fake)
    await flushPromises()
    expect(testId('channel-import-comments-failure').text()).toContain('бот не видит группу обсуждения')
    wrapper!.unmount()

    fake.state.imports.set('-1001', importOf('-1001', { status: 'finished', progress: 100 }))
    open(fake)
    await flushPromises()
    expect(testId('channel-import-result').exists()).toBe(true)
    expect(testId('channel-import-comments-failure').exists()).toBe(false)
  })

  it('puts the comments choice into the form of an export upload', () => {
    const form = channelArchiveForm(new File(['PK'], 'ChatExport.zip'), { importComments: false })
    expect(form.get('importComments')).toBe('false')
    expect(channelArchiveForm(new File(['PK'], 'ChatExport.zip')).has('importComments')).toBe(false)
  })

  it('takes the empty answer of the site server for a channel never imported', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.api.loadImport.mockResolvedValueOnce({ status: 204 })
    open(fake)
    await flushPromises()
    expect(testId('channel-import-choose').exists()).toBe(true)
  })

  it('shows the progress moving on its own and the report at the end', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    await testId('channel-import-start').trigger('click')
    await flushPromises()

    expect(fake.api.startImport).toHaveBeenCalledWith('-1001', {
      since: null,
      copyMedia: true,
      includeReposts: false,
      importComments: true,
    })
    expect(testId('channel-import-progress').text()).toContain('Переносим канал t.me/zapiski')
    expect(testId('channel-import-bar').attributes('aria-valuenow')).toBe('0')

    fake.advance('-1001', { progress: 40, imported: 7, skipped: 1 })
    await vi.advanceTimersByTimeAsync(1000)
    expect(testId('channel-import-bar').attributes('aria-valuenow')).toBe('40')
    expect(testId('channel-import-imported').text()).toBe('7')
    expect(testId('channel-import-skipped').text()).toBe('1')

    fake.advance('-1001', {
      status: 'finished',
      progress: 100,
      imported: 12,
      skipped: 2,
      failed: 1,
      problems: [
        { message: 40, outcome: 'failed', reason: 'invalid', url: 'https://t.me/zapiski/40' },
        { message: 12, outcome: 'skipped', reason: 'repost', url: 'https://t.me/zapiski/12' },
        { message: 3, outcome: 'skipped', reason: 'link_code', url: null },
      ],
    })
    await vi.advanceTimersByTimeAsync(1000)
    const result = testId('channel-import-result')
    expect(result.text()).toContain('Перенос закончен')
    expect(testId('channel-import-imported').text()).toBe('12')
    expect(testId('channel-import-failed').text()).toBe('1')
    const problems = testId('channel-import-problems').findAll('li')
    expect(problems.map((p) => p.text())).toEqual([
      'Ошибка:пост не прошёл проверки платформыОригинал в Telegram',
      'Пропущен:репост из другого каналаОригинал в Telegram',
      'Пропущен:пост с кодом привязки',
    ])
    expect(problems[0]!.get('a').attributes('href')).toBe('https://t.me/zapiski/40')
    expect(wrapper!.emitted('phase')!.at(-1)).toEqual(['result'])

    // The report stays: nothing is asked any more.
    const calls = fake.api.loadImport.mock.calls.length
    await vi.advanceTimersByTimeAsync(5000)
    expect(fake.api.loadImport.mock.calls.length).toBe(calls)
  })

  it('explains that history cannot be read yet and goes on from where it stopped', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set(
      '-1001',
      importOf('-1001', { status: 'stopped', stopReason: 'unavailable', progress: null }),
    )
    open(fake)
    await flushPromises()

    expect(testId('channel-import-result').text()).toContain('Перенос остановлен')
    expect(testId('channel-import-stop').text()).toContain(
      'Платформа пока не умеет читать историю каналов Telegram',
    )
    await testId('channel-import-resume').trigger('click')
    await flushPromises()
    expect(fake.api.startImport).toHaveBeenCalledWith('-1001')
    expect(testId('channel-import-progress').exists()).toBe(true)
    expect(testId('channel-import-bar').attributes('aria-valuetext')).toBe('0%')
  })

  it('asks to give the bot its rights back when it lost them', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set('-1001', importOf('-1001', { status: 'stopped', stopReason: 'no_access' }))
    open(fake)
    await flushPromises()
    expect(testId('channel-import-stop').text()).toContain('Верните боту права администратора')
    expect(testId('channel-import-resume').exists()).toBe(true)
  })

  it('does not offer to go on for an unlinked channel', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set('-1001', importOf('-1001', { status: 'stopped', stopReason: 'unlinked' }))
    open(fake)
    await flushPromises()
    expect(testId('channel-import-stop').text()).toContain('Канал отвязан от блога')
    expect(testId('channel-import-resume').exists()).toBe(false)
  })

  it('says so when the channel is no longer linked at the start', async () => {
    const fake = fakeChannels({ channels: [] })
    open(fake)
    await flushPromises()
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(testId('channel-import-failure').text()).toContain('больше не привязан')
  })

  it('offers «Повторить» when the import could not be read, and leaves on 401', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.fail = 0
    open(fake)
    await flushPromises()
    expect(testId('channel-import-error').text()).toContain('Не удалось загрузить каналы')

    fake.state.fail = 401
    await testId('channel-import-error').get('button').trigger('click')
    await flushPromises()
    expect(wrapper!.emitted('unauthorized')).toHaveLength(1)
  })

  it('keeps the last progress when a look fails and asks again', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set('-1001', importOf('-1001', { progress: 30 }))
    open(fake)
    await flushPromises()
    fake.state.fail = 0
    await vi.advanceTimersByTimeAsync(1000)
    expect(testId('channel-import-bar').attributes('aria-valuenow')).toBe('30')
    fake.state.fail = null
    fake.advance('-1001', { progress: 60 })
    await vi.advanceTimersByTimeAsync(1000)
    expect(testId('channel-import-bar').attributes('aria-valuenow')).toBe('60')
  })
  // E19-08 (ADR-0253): the fallback that needs no access to Telegram — a Telegram Desktop export the author uploads.
  async function chooseArchive(file: File | null) {
    await testId('channel-import-from-archive').setValue(true)
    const input = testId('channel-import-archive')
    Object.defineProperty(input.element, 'files', { value: file ? [file] : [], configurable: true })
    await input.trigger('change')
  }

  it('carries the history over from an export file', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    expect(testId('channel-import-archive').exists()).toBe(false)

    await chooseArchive(null)
    await testId('channel-import-start').trigger('click')
    expect(testId('channel-import-archive-error').text()).toContain('Выберите архив экспорта')
    expect(fake.api.startArchiveImport).not.toHaveBeenCalled()

    const file = new File(['PK'], 'ChatExport.zip', { type: 'application/zip' })
    await chooseArchive(file)
    await testId('channel-import-media').setValue(false)
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(fake.api.startArchiveImport).toHaveBeenCalledWith('-1001', file, {
      since: null,
      copyMedia: false,
      includeReposts: false,
      importComments: true,
    })
    expect(fake.api.startImport).not.toHaveBeenCalled()
    expect(testId('channel-import-progress').exists()).toBe(true)
  })

  it('tells in plain words why an export is refused', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()

    await chooseArchive(new File(['x'], 'notes.txt'))
    await testId('channel-import-start').trigger('click')
    expect(testId('channel-import-archive-error').text()).toContain('Нужен архив ZIP')

    const big = new File(['x'], 'big.zip')
    Object.defineProperty(big, 'size', { value: 2 * 1024 ** 3 })
    await chooseArchive(big)
    await testId('channel-import-start').trigger('click')
    expect(testId('channel-import-archive-error').text()).toContain('больше 1 ГБ')
    expect(fake.api.startArchiveImport).not.toHaveBeenCalled()

    await chooseArchive(new File(['PK'], 'other.zip'))
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(testId('channel-import-archive-error').text()).toContain('Нужен экспорт канала t.me/zapiski')
    expect(testId('channel-import-archive').attributes('aria-invalid')).toBe('true')

    await chooseArchive(new File(['PK'], 'notes.zip'))
    await testId('channel-import-start').trigger('click')
    await flushPromises()
    expect(testId('channel-import-archive-error').text()).toContain('нет файла result.json')
    expect(testId('channel-import-choose').exists()).toBe(true)
  })

  it('offers the export when the platform cannot read the channel', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    fake.state.imports.set(
      '-1001',
      importOf('-1001', { status: 'stopped', stopReason: 'unavailable', progress: null }),
    )
    open(fake)
    await flushPromises()

    await testId('channel-import-from-file').trigger('click')
    expect(testId('channel-import-choose').exists()).toBe(true)
    expect((testId('channel-import-from-archive').element as HTMLInputElement).checked).toBe(true)
    expect(testId('channel-import-archive').exists()).toBe(true)
  })
})
