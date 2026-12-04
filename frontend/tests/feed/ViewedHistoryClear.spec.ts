import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import ViewedHistoryClear from '../../components/feed/ViewedHistoryClear.vue'
import type { ViewedHistoryApi } from '../../api/feeds'
import { useToast } from '../../composables/useToast'

// «Очистить историю» of «Просмотренные» (E08-10, #184, ADR-0195): it asks first, clears through the API and says so;
// a failure keeps the dialog open with a toast. The page against the fake API is in e2e/viewed.spec.ts.
const stubs = { teleport: true }

let wrapper: VueWrapper | undefined
const toasts = () => useToast().toasts.map((toast) => toast.message)
const dialog = () => document.querySelector('[role="dialog"]')
const confirmButton = () => document.querySelector<HTMLButtonElement>('[data-testid="viewed-clear-confirm"]')

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  useToast().clear()
  document.body.innerHTML = ''
})

function mountClear(api: ViewedHistoryApi) {
  wrapper = mount(ViewedHistoryClear, { props: { api }, attachTo: document.body, global: { stubs } })
  return wrapper
}

describe('ViewedHistoryClear', () => {
  it('asks first and clears the history on confirmation', async () => {
    const api = { clear: vi.fn(async () => true) }
    const view = mountClear(api)
    expect(dialog()).toBeNull()

    await view.get('[data-testid="viewed-clear"]').trigger('click')
    await flushPromises()
    expect(dialog()?.textContent).toContain('Очистить историю просмотров?')
    expect(dialog()?.textContent).toContain('скрытые просмотренные посты снова появятся в лентах')
    expect(api.clear).not.toHaveBeenCalled()

    confirmButton()!.click()
    await flushPromises()
    expect(api.clear).toHaveBeenCalledOnce()
    expect(view.emitted('cleared')).toHaveLength(1)
    expect(toasts()).toEqual(['История просмотров очищена'])
    expect(dialog()).toBeNull()
  })

  it('stays open with a toast when clearing fails', async () => {
    const api = { clear: vi.fn(async () => false) }
    const view = mountClear(api)
    await view.get('[data-testid="viewed-clear"]').trigger('click')
    await flushPromises()

    confirmButton()!.click()
    await flushPromises()
    expect(view.emitted('cleared')).toBeUndefined()
    expect(toasts()).toEqual(['Не удалось очистить историю. Попробуйте ещё раз.'])
    expect(dialog()).not.toBeNull()
  })
})
