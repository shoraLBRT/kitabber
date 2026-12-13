import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../src/api/client'
import { durationText, lastDays, periodProblem, refusalText } from '../src/api/metrics'
import MetricsSection from '../src/components/MetricsSection.vue'

// «Метрики» (#188, ADR-0199): an admin reads the platform's metrics over the last days or a period of dates.
type Answer = { status?: number; body?: unknown }

function fakeApi(answer: (query: URLSearchParams) => Answer) {
  const queries: URLSearchParams[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      // The funnels below the metrics (E17-09) ask their own address: tests/funnels.spec.ts.
      if (url.pathname.endsWith('/funnels'))
        return new Response(JSON.stringify({ from: '', to: '', available: true, funnels: [] }), {
          headers: { 'content-type': 'application/json' },
        })
      queries.push(url.searchParams)
      const { status = 200, body } = answer(url.searchParams)
      return new Response(JSON.stringify(body ?? null), {
        status,
        headers: { 'content-type': status < 400 ? 'application/json' : 'application/problem+json' },
      })
    },
  })
  return { api, queries }
}

function metricsOf(from: string, to: string, decided = 2) {
  const days = []
  for (let at = Date.parse(`${from}T00:00:00Z`); at <= Date.parse(`${to}T00:00:00Z`); at += 86_400_000) {
    days.push({
      date: new Date(at).toISOString().slice(0, 10),
      registrations: 1,
      posts: 2,
      queued: 1,
      decided: 0,
    })
  }
  return {
    from,
    to,
    registrations: days.length,
    posts: days.length * 2,
    queued: days.length,
    decided,
    averageDecisionSeconds: decided ? 90_000 : null,
    medianDecisionSeconds: decided ? 600 : null,
    days,
  }
}

describe('the rules of the metrics', () => {
  it('takes the last days up to today', () => {
    const now = new Date('2026-12-04T22:30:00Z')
    expect(lastDays(30, now)).toEqual({ from: '2026-11-05', to: '2026-12-04' })
    expect(lastDays(1, now)).toEqual({ from: '2026-12-04', to: '2026-12-04' })
  })

  it('checks a typed period', () => {
    expect(periodProblem('2026-12-01', '2026-12-04')).toBeUndefined()
    expect(periodProblem('2026-12-04', '2026-12-04')).toBeUndefined()
    expect(periodProblem('', '2026-12-04')).toBe('Укажите обе даты.')
    expect(periodProblem('2026-12-05', '2026-12-04')).toBe('Начало периода позже его конца.')
    expect(periodProblem('2025-12-03', '2026-12-04')).toBe('Период — не длиннее 366 дней.')
    expect(periodProblem('2025-12-04', '2026-12-04')).toBeUndefined()
  })

  it('says the reaction time in words', () => {
    expect(durationText(null)).toBe('—')
    expect(durationText(42)).toBe('42 с')
    expect(durationText(180)).toBe('3 мин')
    expect(durationText(3600)).toBe('1 ч')
    expect(durationText(7500)).toBe('2 ч 5 мин')
    expect(durationText(90_000)).toBe('1 д 1 ч')
    expect(durationText(172_800)).toBe('2 д')
  })

  it('explains a refusal', () => {
    expect(refusalText('403')).toBe('Сводку метрик видит только администратор.')
    expect(refusalText('400', 'Период — не длиннее 366 дней.')).toBe('Период — не длиннее 366 дней.')
    expect(refusalText('500')).toBe('Метрики не загрузились.')
  })
})

describe('MetricsSection', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-12-04T10:00:00Z'))
  })

  afterEach(() => vi.useRealTimers())

  it('reads the last 30 days and shows the totals and every day, newest first', async () => {
    const { api, queries } = fakeApi((q) => ({ body: metricsOf(q.get('from')!, q.get('to')!) }))
    const wrapper = mount(MetricsSection, { props: { api } })
    await flushPromises()
    expect(queries[0].get('from')).toBe('2026-11-05')
    expect(queries[0].get('to')).toBe('2026-12-04')
    expect(wrapper.get('[data-testid="metric-registrations"]').text()).toBe('30')
    expect(wrapper.get('[data-testid="metric-posts"]').text()).toBe('60')
    expect(wrapper.get('[data-testid="metric-queued"]').text()).toBe('30')
    expect(wrapper.get('[data-testid="metric-decided"]').text()).toBe('2')
    expect(wrapper.get('[data-testid="metric-reaction"]').text()).toBe('1 д 1 ч')
    expect(wrapper.get('[data-testid="metric-median"]').text()).toBe('медиана 10 мин')
    const rows = wrapper.findAll('[data-testid="metrics-days"] tbody tr')
    expect(rows).toHaveLength(30)
    expect(rows[0].find('th').text()).toContain('4 дек')
  })

  it('switches to a preset and to typed dates', async () => {
    const { api, queries } = fakeApi((q) => ({ body: metricsOf(q.get('from')!, q.get('to')!, 0) }))
    const wrapper = mount(MetricsSection, { props: { api } })
    await flushPromises()

    await wrapper
      .findAll('button')
      .find((b) => b.text() === '7 дней')!
      .trigger('click')
    await flushPromises()
    expect(queries[1].get('from')).toBe('2026-11-28')
    expect(wrapper.findAll('[data-testid="metrics-days"] tbody tr')).toHaveLength(7)
    expect(wrapper.get('[data-testid="metric-reaction"]').text()).toBe('—')

    const [from, to] = wrapper.findAll('input[type="date"]')
    await from.setValue('2026-10-01')
    await to.setValue('2026-10-02')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect([queries[2].get('from'), queries[2].get('to')]).toEqual(['2026-10-01', '2026-10-02'])
    expect(wrapper.findAll('[data-testid="metrics-days"] tbody tr')).toHaveLength(2)
    expect(wrapper.findAll('button[aria-pressed="true"]')).toHaveLength(0)
  })

  it('refuses a wrong period without asking the API, and says what the API refused', async () => {
    let status = 200
    const { api, queries } = fakeApi((q) =>
      status === 200
        ? { body: metricsOf(q.get('from')!, q.get('to')!) }
        : { status, body: { status, errors: { to: ['Период — не длиннее 366 дней.'] } } },
    )
    const wrapper = mount(MetricsSection, { props: { api } })
    await flushPromises()

    const [from] = wrapper.findAll('input[type="date"]')
    await from.setValue('2026-12-10')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(queries).toHaveLength(1)
    expect(wrapper.get('[role="alert"]').text()).toBe('Начало периода позже его конца.')

    status = 400
    await from.setValue('2026-12-01')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe('Период — не длиннее 366 дней.')
  })
})
