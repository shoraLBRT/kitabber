// Acceptance of E13-08 (#193, ADR-0204): «Личные сообщения» in the privacy settings — who may write (everyone, the
// person's subscriptions, no one) saved at once, a failure puts the previous choice back with a toast; a skeleton while
// loading and «Повторить» when the setting could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { IncomingMessages, MessagePrivacyApi } from '../../api/preferences'
import MessagePrivacyForm from '../../components/settings/MessagePrivacyForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function fakeApi(initial: IncomingMessages | null = 'everyone', save = true): MessagePrivacyApi {
  return { load: vi.fn(async () => initial), save: vi.fn(async () => save) }
}

const radio = (choice: IncomingMessages) =>
  wrapper!.get<HTMLInputElement>(`[data-testid="incoming-${choice}"]`)
const toasts = () => useToast().toasts.map((toast) => toast.message)

describe('MessagePrivacyForm', () => {
  it('shows a skeleton until the setting is read, then the saved choice', async () => {
    wrapper = mount(MessagePrivacyForm, { props: { api: fakeApi('subscriptions') } })
    expect(wrapper.get('[data-testid="message-privacy-loading"]').attributes('aria-busy')).toBe('true')
    await flushPromises()
    expect(wrapper.get('h2').text()).toBe('Личные сообщения')
    expect(radio('subscriptions').element.checked).toBe(true)
    expect(radio('everyone').element.checked).toBe(false)
    expect(wrapper.text()).toContain('Только мои подписки')
  })

  it('saves a choice at once and confirms it', async () => {
    const api = fakeApi()
    wrapper = mount(MessagePrivacyForm, { props: { api } })
    await flushPromises()
    await radio('nobody').setValue(true)
    await flushPromises()
    expect(api.save).toHaveBeenCalledWith('nobody')
    expect(radio('nobody').element.checked).toBe(true)
    expect(toasts()).toContain('Изменения сохранены')
  })

  it('puts the previous choice back when the save failed', async () => {
    wrapper = mount(MessagePrivacyForm, { props: { api: fakeApi('everyone', false) } })
    await flushPromises()
    await radio('nobody').setValue(true)
    await flushPromises()
    expect(radio('everyone').element.checked).toBe(true)
    expect(radio('nobody').element.checked).toBe(false)
    expect(toasts().length).toBe(1)
  })

  it('offers «Повторить» when the setting could not be read', async () => {
    const api = fakeApi(null)
    wrapper = mount(MessagePrivacyForm, { props: { api } })
    await flushPromises()
    expect(wrapper.find('[data-testid="message-privacy-error"]').exists()).toBe(true)
    vi.mocked(api.load).mockResolvedValueOnce('nobody')
    await wrapper.get('button').trigger('click')
    await flushPromises()
    expect(radio('nobody').element.checked).toBe(true)
  })
})
