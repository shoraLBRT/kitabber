// Acceptance of E09-14 (#149): «Кто может комментировать по умолчанию» in the blog settings — the three choices, each
// saved at once; a failure puts the previous choice back with a toast; a skeleton while loading and «Повторить» when the
// default could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { CommentDefaultApi } from '../../api/comment-default'
import type { CommentPolicy } from '../../api/posts'
import CommentDefaultForm from '../../components/settings/CommentDefaultForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function fakeApi(initial: CommentPolicy | null = 'everyone', options: { save?: boolean } = {}) {
  const saved: CommentPolicy[] = []
  const api: CommentDefaultApi = {
    load: vi.fn(async () => initial),
    save: vi.fn(async (value: CommentPolicy) => {
      if (options.save === false) return null
      saved.push(value)
      return value
    }),
  }
  return { api, saved }
}

const select = () => wrapper!.get<HTMLSelectElement>('[data-testid="comment-default-select"]')
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('CommentDefaultForm', () => {
  it('shows a skeleton until the default is read', () => {
    wrapper = mount(CommentDefaultForm, { props: { api: fakeApi().api } })
    expect(wrapper.get('[data-testid="comment-default-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('select').exists()).toBe(false)
  })

  it('offers «Повторить» when the default could not be read', async () => {
    const { api } = fakeApi(null)
    wrapper = mount(CommentDefaultForm, { props: { api } })
    await flushPromises()
    expect(wrapper.get('[data-testid="comment-default-error"]').text()).toContain('Повторить')
    await wrapper.get('button').trigger('click')
    expect(api.load).toHaveBeenCalledTimes(2)
  })

  it('offers the three choices with the saved one selected and a label', async () => {
    wrapper = mount(CommentDefaultForm, { props: { api: fakeApi('subscribers').api } })
    await flushPromises()
    expect(select().element.value).toBe('subscribers')
    expect(
      select()
        .findAll('option')
        .map((option) => option.text()),
    ).toEqual(['Все', 'Только подписчики', 'Никто'])
    expect(wrapper.get('label').text()).toBe('Кто может комментировать по умолчанию')
  })

  it('saves a choice at once and confirms it', async () => {
    const { api, saved } = fakeApi()
    wrapper = mount(CommentDefaultForm, { props: { api } })
    await flushPromises()
    await select().setValue('nobody')
    await flushPromises()
    expect(saved).toEqual(['nobody'])
    expect(select().element.value).toBe('nobody')
    expect(messages()).toContain('Изменения сохранены')
  })

  it('puts the previous choice back when the save fails', async () => {
    wrapper = mount(CommentDefaultForm, { props: { api: fakeApi('everyone', { save: false }).api } })
    await flushPromises()
    await select().setValue('nobody')
    await flushPromises()
    expect(select().element.value).toBe('everyone')
    expect(messages()).toContain('Не удалось сохранить. Попробуйте ещё раз.')
  })
})
