// Acceptance of E12-05 (#202, ADR-0212): the table «событие × канал» — the saved choices, a checkbox saved at once, a
// failure puts it back with a toast; only the channels that deliver have a column; what cannot be turned off is
// disabled; a skeleton while loading and «Повторить» when the settings could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  notificationEvents,
  type NotificationSettings,
  type NotificationSettingsApi,
} from '../../api/notification-settings'
import NotificationSettingsForm from '../../components/settings/NotificationSettingsForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

const settings = (channels = ['site', 'push']): NotificationSettings => ({
  channels,
  events: [...notificationEvents, 'something_new'].map((event) => ({
    event,
    site: true,
    push: event !== 'reactions',
    mail: event === 'mentions',
    required: event === 'moderation' ? ['site'] : [],
    channels: event === 'digest' ? ['mail'] : ['site', 'push', 'mail'],
  })),
})

const fakeApi = (initial: NotificationSettings | null = settings(), save = true) => ({
  load: vi.fn<NotificationSettingsApi['load']>(async () => initial),
  save: vi.fn<NotificationSettingsApi['save']>(async () => save),
})

async function open(api: NotificationSettingsApi): Promise<void> {
  wrapper = mount(NotificationSettingsForm, {
    props: { api },
    attachTo: document.body,
    global: { stubs: { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } } },
  })
  await flushPromises()
}

const box = (event: string, channel: string) =>
  wrapper!.get<HTMLInputElement>(`[data-testid="notify-${event}-${channel}"]`)
const toasts = () => useToast().toasts.map((toast) => toast.message)
const columns = () => wrapper!.findAll('thead th').map((th) => th.text())

describe('NotificationSettingsForm', () => {
  it('shows a skeleton until the settings are read, then the saved choices', async () => {
    const api = fakeApi()
    wrapper = mount(NotificationSettingsForm, {
      props: { api },
      global: { stubs: { NuxtLink: true } },
    })
    expect(wrapper.get('[data-testid="notify-loading"]').attributes('aria-busy')).toBe('true')
    await flushPromises()
    expect(wrapper.find('[data-testid="notify-loading"]').exists()).toBe(false)
    expect(box('reactions', 'site').element.checked).toBe(true)
    expect(box('reactions', 'push').element.checked).toBe(false)
  })

  it('has a row with words for every known event and leaves out an unknown one', async () => {
    await open(fakeApi())
    const rows = wrapper!.findAll('tbody th').map((th) => th.text())
    expect(rows).toHaveLength(notificationEvents.length)
    for (const row of rows) expect(row).toMatch(/^[А-ЯЁ]/u)
  })

  it('names every checkbox by its row and its column', async () => {
    await open(fakeApi())
    const name = box('reactions', 'push')
      .attributes('aria-labelledby')!
      .split(' ')
      .map((part) => document.getElementById(part)!.textContent!.trim())
    expect(name).toEqual(['Реакции на мои посты и комментарии', 'Push'])
  })

  it('has a column only for the channels that deliver', async () => {
    await open(fakeApi(settings(['site'])))
    expect(columns()).toEqual(['Событие', 'Сайт'])
    expect(wrapper!.find('[data-testid="notify-push-hint"]').exists()).toBe(false)
    wrapper!.unmount()

    await open(fakeApi(settings(['site', 'push', 'mail'])))
    expect(columns()).toEqual(['Событие', 'Сайт', 'Push', 'Почта'])
    expect(box('mentions', 'mail').element.checked).toBe(true)
  })

  // E12-07, ADR-0213.
  it('has only the mail for the digest and says where the letters come', async () => {
    const api = fakeApi(settings(['site', 'push', 'mail']))
    await open(api)
    expect(wrapper!.findAll('[data-testid="notify-digest"] td')).toHaveLength(3)
    expect(wrapper!.findAll('[data-testid="notify-digest"] input')).toHaveLength(1)
    expect(wrapper!.get('[data-testid="notify-mail-hint"]').text()).toContain('подтверждённый адрес')
    await box('digest', 'mail').setValue(true)
    await flushPromises()
    expect(api.save.mock.calls).toEqual([['digest', 'mail', true]])
  })

  it('saves one checkbox at once and confirms it', async () => {
    const api = fakeApi()
    await open(api)
    await box('reactions', 'site').setValue(false)
    await flushPromises()
    expect(api.save.mock.calls).toEqual([['reactions', 'site', false]])
    expect(box('reactions', 'site').element.checked).toBe(false)
    expect(toasts()).toEqual(['Изменения сохранены'])
  })

  it('puts the previous choice back when the save failed', async () => {
    await open(fakeApi(settings(), false))
    await box('reactions', 'push').setValue(true)
    await flushPromises()
    expect(box('reactions', 'push').element.checked).toBe(false)
    expect(toasts()).toHaveLength(1)
    expect(toasts()).not.toContain('Изменения сохранены')
  })

  it('sends two quick presses in their order', async () => {
    const api = fakeApi()
    let finish = (_: boolean) => {}
    api.save.mockImplementationOnce(() => new Promise((resolve) => (finish = resolve)))
    await open(api)
    await box('mentions', 'site').setValue(false)
    await box('mentions', 'site').setValue(true)
    expect(api.save).toHaveBeenCalledTimes(1)
    finish(true)
    await flushPromises()
    expect(api.save.mock.calls.map((call) => call[2])).toEqual([false, true])
    expect(box('mentions', 'site').element.checked).toBe(true)
  })

  it('keeps what cannot be turned off checked and disabled, and says why', async () => {
    await open(fakeApi())
    const required = box('moderation', 'site')
    expect(required.element.checked).toBe(true)
    expect(required.element.disabled).toBe(true)
    expect(document.getElementById(required.attributes('aria-describedby')!)!.textContent).toContain(
      'всегда приходят на сайт',
    )
    expect(box('moderation', 'push').element.disabled).toBe(false)
  })

  it('offers «Повторить» when the settings could not be read', async () => {
    const api = fakeApi(null)
    await open(api)
    expect(wrapper!.find('[data-testid="notify-error"]').exists()).toBe(true)
    api.load.mockResolvedValueOnce(settings())
    await wrapper!.get('button').trigger('click')
    await flushPromises()
    expect(wrapper!.find('table').exists()).toBe(true)
  })
})
