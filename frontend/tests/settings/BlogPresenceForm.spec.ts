// Acceptance of E04-09 (#213, ADR-0231): «Показывать, когда я онлайн» in the blog settings — saved at once; a failure puts the
// previous choice back with a toast; a skeleton while loading and «Повторить» when the choice could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { BlogPresenceApi } from '../../api/blog-presence'
import BlogPresenceForm from '../../components/settings/BlogPresenceForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function fakeApi(initial: boolean | null = true, options: { save?: boolean } = {}) {
  const api: BlogPresenceApi = {
    load: vi.fn(async () => initial),
    save: vi.fn(async (value: boolean) => (options.save === false ? null : value)),
  }
  return api
}

const box = () => wrapper!.get<HTMLInputElement>('[data-testid="blog-show-online"]')
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('BlogPresenceForm', () => {
  it('shows a skeleton until the choice is read', () => {
    wrapper = mount(BlogPresenceForm, { props: { api: fakeApi() } })
    expect(wrapper.get('[data-testid="blog-presence-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('input').exists()).toBe(false)
  })

  it('offers «Повторить» when the choice could not be read', async () => {
    const api = fakeApi(null)
    wrapper = mount(BlogPresenceForm, { props: { api } })
    await flushPromises()
    expect(wrapper.get('[data-testid="blog-presence-error"]').text()).toContain('Повторить')
    await wrapper.get('button').trigger('click')
    expect(api.load).toHaveBeenCalledTimes(2)
  })

  it('hides the status at once, with the price named beside the choice, and shows it again', async () => {
    const api = fakeApi()
    wrapper = mount(BlogPresenceForm, { props: { api }, attachTo: document.body })
    await flushPromises()
    expect(box().element.checked).toBe(true)
    const hint = document.getElementById(box().attributes('aria-describedby')!)
    expect(hint?.textContent).toContain('вы тоже не увидите')

    await box().setValue(false)
    await flushPromises()
    expect(box().element.checked).toBe(false)
    expect(messages()).toContain('Изменения сохранены')

    await box().setValue(true)
    await flushPromises()
    expect(vi.mocked(api.save).mock.calls).toEqual([[false], [true]])
  })

  it('puts the previous choice back with a toast when the save fails', async () => {
    wrapper = mount(BlogPresenceForm, { props: { api: fakeApi(true, { save: false }) } })
    await flushPromises()

    await box().setValue(false)
    await flushPromises()

    expect(box().element.checked).toBe(true)
    expect(messages()).toContain('Не удалось сохранить. Попробуйте ещё раз.')
  })
})
