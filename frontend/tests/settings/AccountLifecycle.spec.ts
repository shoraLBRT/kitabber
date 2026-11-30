import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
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

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

async function mounted(api: AccountLifecycleApi, load = true) {
  wrapper = mount(AccountLifecycle, {
    props: { api },
    attachTo: document.body,
    global: { stubs: { teleport: true } },
  })
  if (load) await flushPromises()
  return wrapper
}

async function click(w: VueWrapper, text: string) {
  const button = w.findAll('button').find((b) => b.text() === text)
  expect(button, text).toBeDefined()
  await button!.trigger('click')
  await flushPromises()
}

async function confirm(w: VueWrapper, testId: string) {
  await w.get(`[data-testid="${testId}"]`).trigger('click')
  await flushPromises()
}

describe('AccountLifecycle', () => {
  it('shows loading until the state is read, then the freeze and the delete', async () => {
    let finish: (outcome: LifecycleOutcome) => void = () => {}
    const load = vi.fn(() => new Promise<LifecycleOutcome>((resolve) => (finish = resolve)))
    const w = await mounted(fakeApi({ load }), false)
    await flushPromises()
    expect(w.find('[data-testid="lifecycle-loading"]').exists()).toBe(true)
    expect(w.get('[data-testid="account-lifecycle"]').attributes('aria-busy')).toBe('true')

    finish({ status: 200, body: active })
    await flushPromises()
    expect(w.get('[data-testid="lifecycle-freeze"]').text()).toContain('Заморозить аккаунт')
    expect(w.get('[data-testid="lifecycle-delete"]').text()).toContain('Удалить аккаунт')
  })

  it('offers a retry when the state could not be read', async () => {
    const load = vi
      .fn<AccountLifecycleApi['load']>()
      .mockResolvedValueOnce({ status: 0 })
      .mockResolvedValueOnce({ status: 200, body: frozen })
    const w = await mounted(fakeApi({ load }))
    expect(w.get('[role="alert"]').text()).toContain('Не удалось загрузить состояние аккаунта')

    await click(w, 'Повторить')
    expect(w.get('[data-testid="lifecycle-freeze"]').text()).toContain('Аккаунт заморожен')
  })

  it('freezes only after the confirmation and unfreezes', async () => {
    const api = fakeApi()
    const w = await mounted(api)

    await click(w, 'Заморозить аккаунт')
    expect(document.body.textContent).toContain('Заморозить аккаунт?')
    expect(api.freeze).not.toHaveBeenCalled()
    await confirm(w, 'freeze-confirm')
    expect(api.freeze).toHaveBeenCalledOnce()
    expect(w.get('[role="status"]').text()).toBe('Аккаунт заморожен.')

    await click(w, 'Разморозить')
    expect(api.unfreeze).toHaveBeenCalled()
    expect(w.get('[data-testid="lifecycle-freeze"]').text()).toContain('Заморозка скрывает')
  })

  it('deletes with the chosen fate of the content and restores within the waiting period', async () => {
    const api = fakeApi()
    const w = await mounted(api)

    await click(w, 'Удалить аккаунт')
    expect(document.body.textContent).toContain('Удалить аккаунт?')
    await w.get('input[value="delete"]').setValue(true)
    await confirm(w, 'delete-confirm')
    expect(api.requestDeletion).toHaveBeenCalledWith('delete')
    const pending = w.get('[data-testid="lifecycle-deleting"]').text()
    expect(pending).toContain('Аккаунт будет удалён')
    expect(pending).toContain('2026')
    expect(pending).toContain('будут удалены')
    expect(w.find('[data-testid="lifecycle-freeze"]').exists()).toBe(false)

    await click(w, 'Восстановить аккаунт')
    expect(api.restore).toHaveBeenCalled()
    expect(w.get('[role="status"]').text()).toBe('Аккаунт восстановлен.')
  })

  it('keeps the content by default and can cancel the question', async () => {
    const api = fakeApi()
    const w = await mounted(api)

    await click(w, 'Удалить аккаунт')
    await click(w, 'Отмена')
    expect(w.find('[data-testid="delete-confirm"]').exists()).toBe(false)
    expect(api.requestDeletion).not.toHaveBeenCalled()

    await click(w, 'Удалить аккаунт')
    await confirm(w, 'delete-confirm')
    expect(api.requestDeletion).toHaveBeenCalledWith('anonymize')
  })

  it('says when an action failed or the session ended', async () => {
    const w = await mounted(
      fakeApi({
        freeze: vi.fn(async () => ({ status: 500 })),
        requestDeletion: vi.fn(async () => ({ status: 401 })),
      }),
    )

    await click(w, 'Заморозить аккаунт')
    await confirm(w, 'freeze-confirm')
    expect(w.get('[role="alert"]').text()).toContain('Не удалось выполнить')

    await click(w, 'Удалить аккаунт')
    await confirm(w, 'delete-confirm')
    expect(w.get('[role="alert"]').text()).toBe('Сессия закончилась. Войдите снова.')
  })
})
