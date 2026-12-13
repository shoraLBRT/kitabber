import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { funnelName, isEmpty, shareText, stepName, type Funnels } from '../src/api/funnels'
import FunnelsSection from '../src/components/FunnelsSection.vue'

// The funnels of «Метрики» (E17-09, ADR-0268): loading, empty, unavailable, refused and counted.
type Answer = { status?: number; body?: unknown; wait?: Promise<void> }

function fakeApi(answer: () => Answer) {
  const asked: string[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      asked.push(input.url)
      const { status = 200, body, wait } = answer()
      await wait
      return new Response(JSON.stringify(body ?? null), {
        status,
        headers: { 'content-type': status < 400 ? 'application/json' : 'application/problem+json' },
      })
    },
  })
  return { api, asked }
}

function funnelsOf(signup: number[], publishing: number[], available = true): Funnels {
  const steps = (names: string[], counts: number[]) =>
    names.map((step, i) => ({ step, attempts: counts[i] ?? 0, reached: counts[i] ?? 0 }))
  return {
    from: '2026-11-14',
    to: '2026-12-13',
    available,
    funnels: [
      { funnel: 'signup', steps: steps(['opened', 'code-sent', 'confirmed', 'onboarded'], signup) },
      { funnel: 'publishing', steps: steps(['editor-opened', 'draft-saved', 'published'], publishing) },
    ],
  }
}

const mountWith = (answer: () => Answer) => {
  const { api, asked } = fakeApi(answer)
  return { wrapper: mount(FunnelsSection, { props: { api, from: '2026-11-14', to: '2026-12-13' } }), asked }
}

describe('funnels', () => {
  it('names funnels and steps in Russian and gives shares of the first step', () => {
    expect(funnelName('signup')).toBe('Регистрация')
    expect(stepName('draft-saved')).toBe('Сохранили черновик')
    expect(stepName('new-step')).toBe('new-step')
    expect(shareText(2, 5)).toBe('40 %')
    expect(shareText(0, 0)).toBe('—')
    expect(isEmpty(funnelsOf([], []))).toBe(true)
    expect(isEmpty(funnelsOf([1], []))).toBe(false)
  })

  it('shows loading, then each funnel with attempts, shares and reached', async () => {
    let release = () => {}
    const wait = new Promise<void>((resolve) => (release = resolve))
    const { wrapper, asked } = mountWith(() => ({ body: funnelsOf([10, 6, 4, 2], [5, 3, 1]), wait }))
    await flushPromises()
    expect(wrapper.find('[data-testid="funnels-loading"]').exists()).toBe(true)

    release()
    await flushPromises()
    expect(asked[0]).toBe('http://api.test/api/v1/admin/funnels?from=2026-11-14&to=2026-12-13')
    const signup = wrapper.find('[data-testid="funnel-signup"]')
    expect(signup.find('caption').text()).toBe('Регистрация')
    expect(signup.findAll('tbody tr').map((r) => r.findAll('th, td').map((c) => c.text()))).toEqual([
      ['Открыли регистрацию', '10', '100 %', '10'],
      ['Получили код', '6', '60 %', '6'],
      ['Подтвердили почту', '4', '40 %', '4'],
      ['Прошли знакомство', '2', '20 %', '2'],
    ])
    expect(wrapper.find('[data-testid="funnel-publishing"]').findAll('tbody tr')).toHaveLength(3)
    expect(wrapper.find('[data-testid="funnels-empty"]').exists()).toBe(false)
  })

  it('says when no step came in the period', async () => {
    const { wrapper } = mountWith(() => ({ body: funnelsOf([], []) }))
    await flushPromises()
    expect(wrapper.find('[data-testid="funnels-empty"]').text()).toBe('За период шагов воронок нет.')
  })

  it('says when the analytics database is away instead of showing zeros as a measurement', async () => {
    const { wrapper } = mountWith(() => ({ body: funnelsOf([], [], false) }))
    await flushPromises()
    expect(wrapper.find('[data-testid="funnels-unavailable"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="funnels-empty"]').exists()).toBe(false)
  })

  it('shows a refusal and loads again on «Повторить»', async () => {
    let status = 403
    const { wrapper, asked } = mountWith(() => (status === 403 ? { status } : { body: funnelsOf([1], []) }))
    await flushPromises()
    expect(wrapper.find('[data-testid="funnels-error"]').text()).toBe('Воронки видит только администратор.')

    status = 200
    await wrapper.find('button').trigger('click')
    await flushPromises()
    expect(asked).toHaveLength(2)
    expect(wrapper.find('[data-testid="funnel-signup"]').exists()).toBe(true)
  })
})
