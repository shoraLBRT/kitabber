import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import SignInHistory from '../../components/settings/SignInHistory.vue'
import type { SessionsOutcome, SignInLine, SignInsApi } from '../../api/sessions'

const failed: SignInLine = {
  at: '2026-12-10T09:30:00Z',
  event: 'password',
  provider: null,
  succeeded: false,
  network: '203.0.113.7',
  device: 'Firefox, Linux',
  userAgent: 'Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0',
}
const external: SignInLine = {
  ...failed,
  at: '2026-12-09T08:00:00Z',
  event: 'external',
  provider: 'yandex',
  succeeded: true,
  device: null,
}
const reset: SignInLine = { ...failed, at: '2026-12-01T12:00:00Z', event: 'password_reset', succeeded: true }

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

async function mounted(load: SignInsApi['load']) {
  wrapper = mount(SignInHistory, { props: { api: { load } }, attachTo: document.body })
  await flushPromises()
  return wrapper
}

const rows = (w: VueWrapper) => w.findAll('[data-testid="sign-in"]')

describe('SignInHistory', () => {
  it('shows each sign-in with the way, the result, the time, the device and the network', async () => {
    const w = await mounted(async () => ({ status: 200, body: [failed, external, reset] }))

    expect(rows(w)).toHaveLength(3)
    expect(rows(w)[0]!.text()).toContain('Вход по паролю')
    expect(rows(w)[0]!.text()).toContain('Неудачно')
    expect(rows(w)[0]!.attributes('data-failed')).toBe('true')
    expect(rows(w)[0]!.text()).toContain('Firefox, Linux · сеть 203.0.113.7')
    expect(rows(w)[0]!.find('time').attributes('datetime')).toBe(failed.at)
    expect(rows(w)[0]!.text()).toContain('10 декабря 2026')
    expect(rows(w)[1]!.text()).toContain('Вход через Яндекс')
    expect(rows(w)[1]!.text()).toContain('Успешно')
    expect(rows(w)[1]!.text()).toContain('Неизвестное устройство')
    expect(rows(w)[1]!.attributes('data-failed')).toBeUndefined()
    expect(rows(w)[2]!.text()).toContain('Сброс пароля')
  })

  it('says so when there is nothing yet', async () => {
    const w = await mounted(async () => ({ status: 200, body: [] }))

    expect(w.find('[data-testid="sign-ins-empty"]').text()).toBe('Записей пока нет.')
    expect(rows(w)).toHaveLength(0)
  })

  it('shows a skeleton while loading and offers a retry when the list could not be read', async () => {
    let answer: (value: SessionsOutcome) => void = () => {}
    const load = vi
      .fn<SignInsApi['load']>()
      .mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)))
      .mockResolvedValueOnce({ status: 200, body: [failed] })
    wrapper = mount(SignInHistory, { props: { api: { load } }, attachTo: document.body })
    expect(wrapper.find('[data-testid="sign-ins-loading"]').exists()).toBe(true)
    expect(wrapper.attributes('aria-busy')).toBe('true')

    answer({ status: 502 })
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toContain('Не удалось загрузить последние входы')

    await wrapper.find('button').trigger('click')
    await flushPromises()
    expect(load).toHaveBeenCalledTimes(2)
    expect(rows(wrapper)).toHaveLength(1)
  })
})
