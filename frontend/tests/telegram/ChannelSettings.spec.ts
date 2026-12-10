// Acceptance of #231 (FR-TG-7, ADR-0249), the settings of a linked channel in /settings/telegram: the defaults of the
// target model (posts carried by confirmation, into the blog, every post, no guest comments, the link to the original
// shown), each setting saved as it changes and back to the server's value when the save fails, and the filter checked by
// the form before it is saved.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import ChannelWizard from '../../components/telegram/ChannelWizard.vue'
import { useToast } from '../../composables/useToast'
import { fakeChannels, linked, now } from './fake-channels'

const topics = [
  { id: '0195f3a0-0000-7000-8000-00000000t001', name: 'Сад', nickname: 'garden' },
  { id: '0195f3a0-0000-7000-8000-00000000t002', name: 'Огород', nickname: 'veg' },
]

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

async function open(fake: ReturnType<typeof fakeChannels>) {
  wrapper = mount(ChannelWizard, { props: { api: fake.api, now: () => now, topics } })
  await flushPromises()
  return wrapper
}

const testId = (id: string) => wrapper!.find(`[data-testid="${id}"]`)
const select = (id: string) => testId(id).element as HTMLSelectElement
const box = (id: string) => testId(id).element as HTMLInputElement
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('ChannelSettings', () => {
  it('shows the defaults of the target model', async () => {
    await open(fakeChannels({ channels: [linked()] }))

    expect(select('telegram-relay').value).toBe('confirm')
    expect(wrapper!.text()).toContain('Каждый новый пост придёт уведомлением')
    expect(select('telegram-topic').value).toBe('')
    expect([...select('telegram-topic').options].map((o) => o.text)).toEqual(['В мой блог', 'Сад', 'Огород'])
    expect((testId('telegram-filter-hashtag').element as HTMLInputElement).value).toBe('')
    for (const kind of ['text', 'photo', 'video', 'poll', 'file'])
      expect(box(`telegram-filter-kind-${kind}`).checked).toBe(true)
    expect((testId('telegram-filter-min-length').element as HTMLInputElement).value).toBe('0')
    expect(box('telegram-guest-comments').checked).toBe(false)
    expect(box('telegram-original-link').checked).toBe(true)
    // The bot posts in the author's channel only once they turn the announcements on (E19-19, ADR-0257).
    expect(box('telegram-announcements').checked).toBe(false)
  })

  it('turns the announcements of posts on (E19-19)', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    await open(fake)

    await testId('telegram-announcements').setValue(true)
    await flushPromises()

    expect(fake.api.announcements).toHaveBeenCalledWith('-1001', true)
    expect(fake.state.channels[0]!.announcements).toBe(true)
    expect(messages()).toContain('Анонсы в канале включены')
  })

  it('saves the relay mode, the topic and the guest comments as they change', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    await open(fake)

    await testId('telegram-relay').setValue('auto')
    await flushPromises()
    expect(fake.api.relay).toHaveBeenCalledWith('-1001', 'auto')
    expect(wrapper!.text()).toContain('Новый пост публикуется сам')

    await testId('telegram-topic').setValue(topics[0]!.id)
    await flushPromises()
    expect(fake.api.topic).toHaveBeenCalledWith('-1001', topics[0]!.id)
    expect(fake.state.channels[0]!.topicId).toBe(topics[0]!.id)

    await testId('telegram-topic').setValue('')
    await flushPromises()
    expect(fake.api.topic).toHaveBeenLastCalledWith('-1001', null)

    await testId('telegram-guest-comments').setValue(true)
    await flushPromises()
    expect(fake.api.guestComments).toHaveBeenCalledWith('-1001', true)
    expect(fake.state.channels[0]!.guestComments).toBe(true)
    expect(messages()).toContain('Комментарии из Telegram включены')
    expect(messages()).toContain('Настройка сохранена')
  })

  it('puts a setting back when the save fails', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    await open(fake)

    fake.state.fail = 0
    await testId('telegram-relay').setValue('off')
    await flushPromises()
    await testId('telegram-guest-comments').setValue(true)
    await flushPromises()

    expect(select('telegram-relay').value).toBe('confirm')
    expect(box('telegram-guest-comments').checked).toBe(false)
    expect(messages()).toContain('Не получилось. Проверьте соединение и попробуйте ещё раз.')
  })

  it('tells when a topic takes no more posts and keeps the blog', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    await open(fake)
    const option = document.createElement('option')
    option.value = 'hidden-topic'
    select('telegram-topic').append(option)

    await testId('telegram-topic').setValue('hidden-topic')
    await flushPromises()

    expect(select('telegram-topic').value).toBe('')
    expect(messages()).toContain('В эту тему больше не пишут. Выберите другую.')
  })

  it('checks the filter, then saves it', async () => {
    const fake = fakeChannels({ channels: [linked()] })
    await open(fake)

    await testId('telegram-filter-hashtag').setValue('два слова')
    for (const kind of ['text', 'photo', 'video', 'poll', 'file'])
      await testId(`telegram-filter-kind-${kind}`).setValue(false)
    await testId('telegram-filter-min-length').setValue('много')
    await testId('telegram-filter').trigger('submit')
    await flushPromises()
    expect(fake.api.filter).not.toHaveBeenCalled()
    expect(wrapper!.text()).toContain('Хэштег — буквы, цифры и _')
    expect(wrapper!.text()).toContain('Отметьте хотя бы один вид постов.')
    expect(wrapper!.text()).toMatch(/Целое число от 0 до 4\s?096\./)

    await testId('telegram-filter-hashtag').setValue(' #Сад ')
    await testId('telegram-filter-kind-text').setValue(true)
    await testId('telegram-filter-kind-photo').setValue(true)
    await testId('telegram-filter-min-length').setValue('100')
    await testId('telegram-filter').trigger('submit')
    await flushPromises()

    expect(fake.api.filter).toHaveBeenCalledWith('-1001', {
      hashtag: 'Сад',
      kinds: ['text', 'photo'],
      minLength: 100,
    })
    expect(fake.state.channels[0]!.filter).toEqual({
      hashtag: 'сад',
      kinds: ['text', 'photo'],
      minLength: 100,
    })
    expect((testId('telegram-filter-hashtag').element as HTMLInputElement).value).toBe('#сад')
    expect(messages()).toContain('Фильтр сохранён')
  })
})
