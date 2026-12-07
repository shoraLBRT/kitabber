import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import UnsubscribeForm from '../../components/notifications/UnsubscribeForm.vue'
import type { UnsubscribeApi } from '../../api/unsubscribe'
import { NuxtLink } from '../shell/fixtures'

// The page of a letter's unsubscribe link (E12-08, ADR-0214): its states. The page against the fake API and the one-click
// POST are in e2e/unsubscribe.spec.ts.
const ok = (body: unknown) => async () => ({ status: 200, body })

function fakeApi(overrides: Partial<UnsubscribeApi> = {}): UnsubscribeApi {
  return {
    check: vi.fn(ok({ list: 'notifications', subscribed: true })),
    unsubscribe: vi.fn(ok({ list: 'notifications', undo: 'undo-token' })),
    undo: vi.fn(ok({ list: 'notifications', subscribed: true })),
    ...overrides,
  }
}

let wrapper: ReturnType<typeof mount>
async function open(api: UnsubscribeApi) {
  wrapper = mount(UnsubscribeForm, {
    props: { api, token: 'signed' },
    attachTo: document.body,
    global: { components: { NuxtLink } },
  })
  await flushPromises()
}
const button = (text: string) => wrapper.findAll('button').find((b) => b.text() === text)
const press = async (text: string) => {
  await button(text)!.trigger('click')
  await flushPromises()
}

afterEach(() => wrapper?.unmount())

describe('UnsubscribeForm', () => {
  it('turns nothing off until the button is pressed', async () => {
    const api = fakeApi()
    await open(api)
    expect(wrapper.text()).toContain('Больше не присылать письма об уведомлениях?')
    expect(api.check).toHaveBeenCalledWith('signed')
    expect(api.unsubscribe).not.toHaveBeenCalled()
  })

  it('unsubscribes, offers the way back and the settings, and keeps the focus on the page', async () => {
    const api = fakeApi()
    await open(api)
    await press('Отписаться')
    expect(api.unsubscribe).toHaveBeenCalledWith('signed')
    expect(wrapper.get('[role="status"]').text()).toContain('Письма об уведомлениях отключены.')
    expect(document.activeElement?.id).toBe('unsubscribe-title')
    expect(wrapper.get('a').attributes('href')).toBe('/settings/notifications')

    await press('Вернуть письма')
    expect(api.undo).toHaveBeenCalledWith('undo-token')
    expect(wrapper.get('[role="status"]').text()).toBe('Письма об уведомлениях снова приходят.')
    expect(button('Вернуть письма')).toBeUndefined()
  })

  it('names the digest, and says it is off already without a way back', async () => {
    await open(fakeApi({ check: ok({ list: 'digest', subscribed: false }) }))
    expect(wrapper.text()).toContain('Подборка постов недели отключена.')
    expect(wrapper.findAll('button')).toHaveLength(0)
  })

  it('shows a skeleton while the link is checked', async () => {
    await open(fakeApi({ check: () => new Promise(() => {}) }))
    expect(wrapper.attributes('data-state')).toBe('loading')
    expect(wrapper.text()).toContain('Проверяем ссылку')
  })

  it('leads from a link nobody signed to the settings', async () => {
    await open(fakeApi({ check: async () => ({ status: 404 }) }))
    expect(wrapper.text()).toContain('Ссылка неполная или устарела')
    expect(wrapper.findAll('button')).toHaveLength(0)
    expect(wrapper.find('a').exists()).toBe(true)
  })

  it('tries a failed check again', async () => {
    const check = vi
      .fn<UnsubscribeApi['check']>()
      .mockResolvedValueOnce({ status: 0 })
      .mockImplementation(ok({ list: 'digest', subscribed: true }))
    await open(fakeApi({ check }))
    expect(wrapper.text()).toContain('Не удалось проверить ссылку.')
    await press('Повторить')
    expect(wrapper.text()).toContain('Больше не присылать подборку постов недели?')
  })

  it('says that the unsubscription failed and keeps the button', async () => {
    await open(fakeApi({ unsubscribe: async () => ({ status: 429 }) }))
    await press('Отписаться')
    expect(wrapper.get('[role="alert"]').text()).toBe('Не получилось. Попробуйте ещё раз.')
    expect(button('Отписаться')).toBeDefined()
  })
})
