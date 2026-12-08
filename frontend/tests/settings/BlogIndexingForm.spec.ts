// Acceptance of #586 (ADR-0228): «Скрыть блог от поисковиков» in the blog settings — saved at once; a failure puts the
// previous choice back with a toast; a skeleton while loading and «Повторить» when the choice could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { BlogIndexingApi } from '../../api/blog-indexing'
import BlogIndexingForm from '../../components/settings/BlogIndexingForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function fakeApi(initial: boolean | null = false, options: { save?: boolean } = {}) {
  const api: BlogIndexingApi = {
    load: vi.fn(async () => initial),
    save: vi.fn(async (value: boolean) => (options.save === false ? null : value)),
  }
  return api
}

const box = () => wrapper!.get<HTMLInputElement>('[data-testid="blog-no-index"]')
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('BlogIndexingForm', () => {
  it('shows a skeleton until the choice is read', () => {
    wrapper = mount(BlogIndexingForm, { props: { api: fakeApi() } })
    expect(wrapper.get('[data-testid="blog-indexing-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('input').exists()).toBe(false)
  })

  it('offers «Повторить» when the choice could not be read', async () => {
    const api = fakeApi(null)
    wrapper = mount(BlogIndexingForm, { props: { api } })
    await flushPromises()
    expect(wrapper.get('[data-testid="blog-indexing-error"]').text()).toContain('Повторить')
    await wrapper.get('button').trigger('click')
    expect(api.load).toHaveBeenCalledTimes(2)
  })

  it('closes the blog to search engines at once and opens it again', async () => {
    const api = fakeApi()
    wrapper = mount(BlogIndexingForm, { props: { api } })
    await flushPromises()
    expect(box().element.checked).toBe(false)

    await box().setValue(true)
    await flushPromises()
    expect(box().element.checked).toBe(true)
    expect(messages()).toContain('Изменения сохранены')

    await box().setValue(false)
    await flushPromises()
    expect(vi.mocked(api.save).mock.calls).toEqual([[true], [false]])
  })

  it('puts the previous choice back with a toast when the save fails', async () => {
    wrapper = mount(BlogIndexingForm, { props: { api: fakeApi(true, { save: false }) } })
    await flushPromises()

    await box().setValue(false)
    await flushPromises()

    expect(box().element.checked).toBe(true)
    expect(messages()).toContain('Не удалось сохранить. Попробуйте ещё раз.')
  })
})
