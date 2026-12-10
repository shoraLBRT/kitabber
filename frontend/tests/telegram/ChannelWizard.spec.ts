// Acceptance of #225 (FR-TG-1, ADR-0238), the linking steps of the channel wizard: the empty list, the one-time code
// with what to do with it, the channel the code was seen in appearing on its own (the screen asks every `pollMs`), the
// author's confirmation, the failures in plain words (a channel of another blog, an expired code, a code not seen yet),
// the unlinking with a warning, and the loading and failure states.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import ChannelWizard from '../../components/telegram/ChannelWizard.vue'
import { useToast } from '../../composables/useToast'
import { fakeChannels, linked, now } from './fake-channels'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => {
  vi.useFakeTimers()
  useToast().clear()
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.useRealTimers()
})

function open(fake: ReturnType<typeof fakeChannels>, bot = '') {
  wrapper = mount(ChannelWizard, { props: { api: fake.api, bot, pollMs: 1000, now: () => now } })
  return wrapper
}

const testId = (id: string) => wrapper!.find(`[data-testid="${id}"]`)
const currentStep = () => wrapper!.find('[aria-current="step"]').text()
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('ChannelWizard', () => {
  it('shows a skeleton until the channels are read', () => {
    open(fakeChannels())
    expect(testId('telegram-loading').attributes('aria-busy')).toBe('true')
  })

  it('offers «Повторить» when the channels could not be read', async () => {
    const fake = fakeChannels()
    fake.state.fail = 0
    open(fake)
    await flushPromises()
    expect(testId('telegram-error').text()).toContain('Не удалось загрузить каналы')
    fake.state.fail = null
    await testId('telegram-error').get('button').trigger('click')
    await flushPromises()
    expect(testId('telegram-empty').text()).toBe('Каналы ещё не привязаны')
  })

  it('links a channel: the code, the channel seen on its own, the confirmation, then the import', async () => {
    const fake = fakeChannels()
    open(fake, 'platform_bot')
    await flushPromises()
    expect(testId('telegram-steps').exists()).toBe(false)

    await testId('telegram-link-start').trigger('click')
    await flushPromises()
    expect(currentStep()).toContain('Привязка')
    expect(testId('telegram-code').text()).toBe('ABCD-EFGH-JKLM')
    expect(testId('telegram-link').text()).toContain('Добавьте @platform_bot администратором канала')
    expect(testId('telegram-link').find('a[href="https://t.me/platform_bot"]').exists()).toBe(true)
    expect(testId('telegram-waiting').text()).toBe('Ждём код в канале…')
    expect(testId('telegram-confirm').exists()).toBe(false)

    fake.seeCode('-1001', 'Записки')
    await vi.advanceTimersByTimeAsync(1000)
    expect(testId('telegram-seen-channel').text()).toBe('Записки')
    expect(testId('telegram-waiting').exists()).toBe(false)

    await testId('telegram-confirm').trigger('click')
    await flushPromises()
    expect(fake.api.confirm).toHaveBeenCalledTimes(1)
    expect(messages()).toContain('Канал привязан')
    expect(testId('channel-import-choose').exists()).toBe(true)
    expect(currentStep()).toContain('Что переносим')

    // «Не сейчас» goes back to the list, where the channel now is.
    await testId('channel-import-choose').findAll('button').at(-1)!.trigger('click')
    expect(testId('telegram-channel').text()).toContain('t.me/zapiski')
  })

  it('names the platform bot when the site does not know its username', async () => {
    open(fakeChannels())
    await flushPromises()
    await testId('telegram-link-start').trigger('click')
    await flushPromises()
    expect(testId('telegram-link').text()).toContain('Добавьте бота платформы администратором канала')
  })

  it('takes up the open request after a reload', async () => {
    const fake = fakeChannels()
    await fake.api.request()
    fake.seeCode()
    open(fake)
    await flushPromises()
    expect(testId('telegram-code').text()).toBe('ABCD-EFGH-JKLM')
    expect(testId('telegram-confirm').exists()).toBe(true)
  })

  it('explains a channel linked to another blog', async () => {
    const fake = fakeChannels()
    await fake.api.request()
    fake.seeCode('-1009')
    fake.state.taken.add('-1009')
    open(fake)
    await flushPromises()
    await testId('telegram-confirm').trigger('click')
    await flushPromises()
    expect(testId('telegram-failure').text()).toContain('уже привязан к другому блогу')
  })

  it('explains a code not seen yet', async () => {
    const fake = fakeChannels()
    await fake.api.request()
    fake.seeCode()
    open(fake)
    await flushPromises()
    fake.state.request = { ...fake.state.request!, seen: null }
    await testId('telegram-confirm').trigger('click')
    await flushPromises()
    expect(testId('telegram-failure').text()).toContain('Код ещё не появился в канале')
  })

  it('offers a new code for an expired one', async () => {
    const fake = fakeChannels({
      request: { code: 'OLDC-ODEX-XXXX', expiresAt: new Date(now - 1000).toISOString(), seen: null },
    })
    open(fake)
    await flushPromises()
    expect(testId('telegram-link').text()).toContain('Код устарел')
    await testId('telegram-new-code').trigger('click')
    await flushPromises()
    expect(testId('telegram-code').text()).toBe('ABCD-EFGH-JKLM')
  })

  it('cancels the request and gets a new code for a channel that is not the author’s', async () => {
    const fake = fakeChannels()
    await fake.api.request()
    fake.seeCode()
    open(fake)
    await flushPromises()
    await testId('telegram-not-mine').trigger('click')
    await flushPromises()
    expect(fake.api.request).toHaveBeenCalledTimes(2)
    expect(testId('telegram-waiting').exists()).toBe(true)

    await testId('telegram-cancel').trigger('click')
    await flushPromises()
    expect(fake.api.cancel).toHaveBeenCalledTimes(1)
    expect(testId('telegram-empty').exists()).toBe(true)
  })

  it('unlinks a channel after a warning, keeping its posts unless the author hides them (E19-18)', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    await testId('telegram-unlink').trigger('click')
    const confirm = testId('telegram-unlink-confirm')
    expect(confirm.text()).toContain('Что сделать с уже перенесёнными постами')
    expect(confirm.text()).toContain('Комментарии из Telegram под постами канала удаляются в любом случае')
    const choice = (value: string) =>
      confirm.get(`input[type="radio"][value="${value}"]`).element as HTMLInputElement
    expect(choice('keep').checked).toBe(true)
    await confirm.get('input[value="hide"]').setValue(true)
    await testId('telegram-unlink-yes').trigger('click')
    await flushPromises()
    expect(fake.api.unlink).toHaveBeenCalledWith('-1001', 'hide')
    expect(messages()).toContain('Канал отвязан')
    expect(testId('telegram-empty').exists()).toBe(true)
  })

  it('hides and shows the link to the original on the channel’s posts (E19-12, FR-TG-5)', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    const box = () => testId('telegram-original-link').element as HTMLInputElement
    expect(box().checked).toBe(true)
    expect(wrapper!.text()).toContain('Пометка «из Telegram» остаётся в любом случае')

    await testId('telegram-original-link').setValue(false)
    await flushPromises()
    expect(fake.api.originalLink).toHaveBeenCalledWith('-1001', false)
    expect(fake.state.channels[0]!.originalLink).toBe(false)
    expect(messages()).toContain('Ссылка на оригинал скрыта')

    fake.state.fail = 0
    await testId('telegram-original-link').setValue(true)
    await flushPromises()
    // The connection failed: the box shows again what the server keeps.
    expect(box().checked).toBe(false)
    expect(messages()).toContain('Не получилось. Проверьте соединение и попробуйте ещё раз.')
  })

  it('opens the import of a linked channel at its report', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    open(fake)
    await flushPromises()
    await testId('telegram-import').trigger('click')
    await flushPromises()
    expect(fake.api.loadImport).toHaveBeenCalledWith('-1001')
    expect(testId('channel-import-choose').exists()).toBe(true)
  })

  it('leaves for sign-in on 401', async () => {
    const fake = fakeChannels()
    fake.state.fail = 401
    open(fake)
    await flushPromises()
    expect(wrapper!.emitted('unauthorized')).toHaveLength(1)
  })
})
