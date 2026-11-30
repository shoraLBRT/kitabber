import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import AccountLifecycle from '../../components/settings/AccountLifecycle.vue'
import type {
  AccountLifecycleApi,
  AccountLifecycleState,
  LifecycleOutcome,
} from '../../api/account-lifecycle'

const active: AccountLifecycleState = {
  frozenAt: null,
  deletionRequestedAt: null,
  erasureAt: null,
  content: null,
}
const frozen: AccountLifecycleState = { ...active, frozenAt: '2026-11-20T10:00:00Z' }
const deleting: AccountLifecycleState = {
  ...active,
  deletionRequestedAt: '2026-11-20T10:00:00Z',
  erasureAt: '2026-12-20T10:00:00Z',
  content: 'delete',
}

function fakeApi(overrides: Partial<AccountLifecycleApi> = {}): AccountLifecycleApi {
  return {
    load: vi.fn(async () => ({ status: 200, body: active })),
    freeze: vi.fn(async () => ({ status: 200, body: frozen })),
    unfreeze: vi.fn(async () => ({ status: 200, body: active })),
    requestDeletion: vi.fn(async () => ({ status: 200, body: deleting })),
    restore: vi.fn(async () => ({ status: 200, body: active })),
    ...overrides,
  }
}

async function mounted(api: AccountLifecycleApi) {
  const wrapper = mount(AccountLifecycle, { props: { api } })
  await flushPromises()
  return wrapper
}

async function click(wrapper: ReturnType<typeof mount>, text: string) {
  const button = wrapper.findAll('button').find((b) => b.text() === text)
  expect(button, text).toBeDefined()
  await button!.trigger('click')
  await flushPromises()
}

describe('AccountLifecycle', () => {
  it('shows loading until the state is read, then the freeze and the delete', async () => {
    let finish: (outcome: LifecycleOutcome) => void = () => {}
    const load = vi.fn(() => new Promise<LifecycleOutcome>((resolve) => (finish = resolve)))
    const wrapper = mount(AccountLifecycle, { props: { api: fakeApi({ load }) } })
    await flushPromises()
    expect(wrapper.find('[data-testid="lifecycle-loading"]').exists()).toBe(true)
    expect(wrapper.get('[data-testid="account-lifecycle"]').attributes('aria-busy')).toBe('true')

    finish({ status: 200, body: active })
    await flushPromises()
    expect(wrapper.get('[data-testid="lifecycle-freeze"]').text()).toContain('Заморозить аккаунт')
    expect(wrapper.get('[data-testid="lifecycle-delete"]').text()).toContain('Удалить аккаунт')
  })

  it('offers a retry when the state could not be read', async () => {
    const load = vi
      .fn<AccountLifecycleApi['load']>()
      .mockResolvedValueOnce({ status: 0 })
      .mockResolvedValueOnce({ status: 200, body: frozen })
    const wrapper = await mounted(fakeApi({ load }))
    expect(wrapper.get('[role="alert"]').text()).toContain('Не удалось загрузить состояние аккаунта')

    await click(wrapper, 'Повторить')
    expect(wrapper.get('[data-testid="lifecycle-freeze"]').text()).toContain('Аккаунт заморожен')
  })

  it('freezes and unfreezes the account', async () => {
    const api = fakeApi()
    const wrapper = await mounted(api)

    await click(wrapper, 'Заморозить аккаунт')
    expect(api.freeze).toHaveBeenCalled()
    expect(wrapper.get('[role="status"]').text()).toBe('Аккаунт заморожен.')

    await click(wrapper, 'Разморозить')
    expect(api.unfreeze).toHaveBeenCalled()
    expect(wrapper.get('[data-testid="lifecycle-freeze"]').text()).toContain('Заморозка скрывает')
  })

  it('deletes with the chosen fate of the content and restores within the waiting period', async () => {
    const api = fakeApi()
    const wrapper = await mounted(api)

    await click(wrapper, 'Удалить аккаунт')
    await wrapper.get('input[value="delete"]').setValue(true)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.requestDeletion).toHaveBeenCalledWith('delete')
    const pending = wrapper.get('[data-testid="lifecycle-deleting"]').text()
    expect(pending).toContain('Аккаунт будет удалён')
    expect(pending).toContain('2026')
    expect(pending).toContain('будут удалены')
    expect(wrapper.find('[data-testid="lifecycle-freeze"]').exists()).toBe(false)

    await click(wrapper, 'Восстановить аккаунт')
    expect(api.restore).toHaveBeenCalled()
    expect(wrapper.get('[role="status"]').text()).toBe('Аккаунт восстановлен.')
  })

  it('keeps the content by default and can cancel the question', async () => {
    const api = fakeApi()
    const wrapper = await mounted(api)

    await click(wrapper, 'Удалить аккаунт')
    await click(wrapper, 'Отмена')
    expect(wrapper.find('form').exists()).toBe(false)

    await click(wrapper, 'Удалить аккаунт')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.requestDeletion).toHaveBeenCalledWith('anonymize')
  })

  it('says when an action failed or the session ended', async () => {
    const wrapper = await mounted(
      fakeApi({
        freeze: vi.fn(async () => ({ status: 500 })),
        requestDeletion: vi.fn(async () => ({ status: 401 })),
      }),
    )

    await click(wrapper, 'Заморозить аккаунт')
    expect(wrapper.get('[role="alert"]').text()).toContain('Не удалось выполнить')

    await click(wrapper, 'Удалить аккаунт')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe('Сессия закончилась. Войдите снова.')
  })
})
