// Acceptance of E04-10 (#181): «Скрыть профиль» and «Показывать посты всем» in the privacy settings — each choice saved
// at once, a failure puts the previous choice back with a toast; «Показывать посты всем» is disabled while the profile is
// open; a skeleton while loading and «Повторить» when the privacy could not be read.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PrivacyApi, ProfilePrivacy } from '../../api/privacy'
import ProfilePrivacyForm from '../../components/settings/ProfilePrivacyForm.vue'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => useToast().clear())
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function fakeApi(
  initial: ProfilePrivacy | null = { hiddenProfile: false, showPostsToEveryone: true },
  options: { save?: boolean } = {},
) {
  const saved: ProfilePrivacy[] = []
  const api: PrivacyApi = {
    load: vi.fn(async () => initial),
    save: vi.fn(async (value: ProfilePrivacy) => {
      if (options.save === false) return null
      saved.push(value)
      return value
    }),
  }
  return { api, saved }
}

const hidden = () => wrapper!.get<HTMLInputElement>('[data-testid="hidden-profile"]')
const showAll = () => wrapper!.get<HTMLInputElement>('[data-testid="show-posts-to-everyone"]')
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('ProfilePrivacyForm', () => {
  it('shows a skeleton until the privacy is read', () => {
    wrapper = mount(ProfilePrivacyForm, { props: { api: fakeApi().api } })
    expect(wrapper.get('[data-testid="profile-privacy-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.findAll('input')).toHaveLength(0)
  })

  it('offers «Повторить» when the privacy could not be read', async () => {
    const { api } = fakeApi(null)
    wrapper = mount(ProfilePrivacyForm, { props: { api } })
    await flushPromises()
    expect(wrapper.get('[data-testid="profile-privacy-error"]').text()).toContain('Повторить')
    await wrapper.get('button').trigger('click')
    expect(api.load).toHaveBeenCalledTimes(2)
  })

  it('keeps «Показывать посты всем» disabled while the profile is open', async () => {
    wrapper = mount(ProfilePrivacyForm, { props: { api: fakeApi().api } })
    await flushPromises()
    expect(hidden().element.checked).toBe(false)
    expect(showAll().element.checked).toBe(true)
    expect(showAll().element.disabled).toBe(true)
  })

  it('hides the profile at once and then lets the posts be kept from guests', async () => {
    const { api, saved } = fakeApi()
    wrapper = mount(ProfilePrivacyForm, { props: { api } })
    await flushPromises()

    await hidden().setValue(true)
    await flushPromises()
    expect(showAll().element.disabled).toBe(false)
    await showAll().setValue(false)
    await flushPromises()

    expect(saved).toEqual([
      { hiddenProfile: true, showPostsToEveryone: true },
      { hiddenProfile: true, showPostsToEveryone: false },
    ])
    expect(messages()).toContain('Изменения сохранены')
  })

  it('puts the previous choice back with a toast when the save fails', async () => {
    wrapper = mount(ProfilePrivacyForm, { props: { api: fakeApi(undefined, { save: false }).api } })
    await flushPromises()

    await hidden().setValue(true)
    await flushPromises()

    expect(hidden().element.checked).toBe(false)
    expect(messages()).toContain('Не удалось сохранить. Попробуйте ещё раз.')
  })
})
