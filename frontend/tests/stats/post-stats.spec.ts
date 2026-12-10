import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import PostStats from '../../components/stats/PostStats.vue'
import {
  presetPeriod,
  type PostStats as Stats,
  type PostStatsApi,
  type StatsOutcome,
} from '../../api/post-stats'

// The statistics of a post (E16-19, FR-STATS, ADR-0251): the period, the numbers, the sources and every state of the
// page. Who may see them and the counting are tested on the server (PostStatsApiTests); the page against the fake API
// in both profiles in e2e/post-stats.spec.ts.
const postId = '0195f3a0-0000-7000-8000-0000000000c1'
const today = '2026-12-10'

function stats(overrides: Partial<Stats> = {}): Stats {
  const days = [
    { day: '2026-12-09', impressions: 10, opens: 4, readThroughs: 1 },
    { day: '2026-12-10', impressions: 30, opens: 8, readThroughs: 3 },
  ]
  return {
    postId,
    title: 'Про котов',
    origin: 'native',
    publishedAt: '2026-11-20T10:00:00Z',
    viewCount: 120,
    from: '2026-12-09',
    to: today,
    available: true,
    impressions: 40,
    opens: 12,
    readThroughs: 4,
    days,
    sources: [
      { source: 'feed', opens: 7 },
      { source: 'telegram', opens: 5 },
    ],
    ...overrides,
  }
}

function fakeApi(...answers: StatsOutcome[]): PostStatsApi & { get: ReturnType<typeof vi.fn> } {
  const queue = [...answers]
  return { get: vi.fn(async () => queue.shift() ?? answers.at(-1)!) }
}

async function mountStats(api: PostStatsApi) {
  const wrapper = mount(PostStats, { props: { postId, api, today } })
  await flushPromises()
  return wrapper
}

describe('PostStats', () => {
  it('shows the totals, the sources and the days, the newest first, for the last 30 days', async () => {
    const api = fakeApi({ status: 200, body: stats() })
    const wrapper = await mountStats(api)

    expect(api.get).toHaveBeenCalledWith(postId, presetPeriod(30, today))
    expect(wrapper.get('[data-testid="stats-impressions"]').text()).toBe('40')
    expect(wrapper.get('[data-testid="stats-opens"]').text()).toBe('12')
    expect(wrapper.get('[data-testid="stats-read-throughs"]').text()).toBe('4')
    expect(wrapper.findAll('[data-testid="stats-sources"] tbody tr').map((row) => row.text())).toEqual([
      'Ленты7',
      'Telegram5',
    ])
    const days = wrapper.findAll('[data-testid="stats-days"] tbody tr')
    expect(days).toHaveLength(2)
    expect(days[0]!.text()).toContain('30')
    expect(wrapper.find('[data-testid="stats-telegram"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="stats-preset-30"]').attributes('aria-pressed')).toBe('true')
  })

  it('marks a post carried over from Telegram', async () => {
    const wrapper = await mountStats(fakeApi({ status: 200, body: stats({ origin: 'telegram' }) }))

    expect(wrapper.get('[data-testid="stats-telegram"]').text()).toContain('Telegram')
  })

  it('reads another period: a preset, or the days the author chose', async () => {
    const api = fakeApi({ status: 200, body: stats() })
    const wrapper = await mountStats(api)

    await wrapper.get('[data-testid="stats-preset-7"]').trigger('click')
    await flushPromises()
    expect(api.get).toHaveBeenLastCalledWith(postId, { from: '2026-12-04', to: today })

    await wrapper.get('[data-testid="stats-preset-custom"]').trigger('click')
    await wrapper.get('[data-testid="stats-from"]').setValue('2026-11-01')
    await wrapper.get('[data-testid="stats-to"]').setValue('2026-11-15')
    await wrapper.get('[data-testid="stats-custom"]').trigger('submit')
    await flushPromises()
    expect(api.get).toHaveBeenLastCalledWith(postId, { from: '2026-11-01', to: '2026-11-15' })
  })

  it('does not ask for a period that ends before it starts or is longer than 366 days', async () => {
    const api = fakeApi({ status: 200, body: stats() })
    const wrapper = await mountStats(api)
    await wrapper.get('[data-testid="stats-preset-custom"]').trigger('click')

    await wrapper.get('[data-testid="stats-from"]').setValue('2026-12-05')
    await wrapper.get('[data-testid="stats-to"]').setValue('2026-12-01')
    await wrapper.get('[data-testid="stats-custom"]').trigger('submit')
    expect(wrapper.find('[data-testid="stats-invalid"]').exists()).toBe(true)

    await wrapper.get('[data-testid="stats-from"]').setValue('2025-01-01')
    await wrapper.get('[data-testid="stats-to"]').setValue('2026-12-01')
    await wrapper.get('[data-testid="stats-custom"]').trigger('submit')
    expect(wrapper.find('[data-testid="stats-invalid"]').exists()).toBe(true)
    expect(api.get).toHaveBeenCalledTimes(1)
  })

  it('says when the period had no views', async () => {
    const empty = stats({
      impressions: 0,
      opens: 0,
      readThroughs: 0,
      sources: [],
      days: [{ day: today, impressions: 0, opens: 0, readThroughs: 0 }],
    })
    const wrapper = await mountStats(fakeApi({ status: 200, body: empty }))

    expect(wrapper.find('[data-testid="stats-empty"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="stats-days"]').exists()).toBe(false)
  })

  it('says the numbers are unavailable rather than showing zeros as if nobody read', async () => {
    const wrapper = await mountStats(
      fakeApi({
        status: 200,
        body: stats({ available: false, impressions: 0, opens: 0, readThroughs: 0, sources: [] }),
      }),
    )

    expect(wrapper.find('[data-testid="stats-unavailable"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="stats-empty"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="stats-days"]').exists()).toBe(false)
  })

  it('shows the loading state, then an error with a retry', async () => {
    let answer: (value: StatsOutcome) => void = () => {}
    const api = fakeApi({ status: 200, body: stats() })
    api.get.mockImplementationOnce(() => new Promise<StatsOutcome>((resolve) => (answer = resolve)))
    const wrapper = mount(PostStats, { props: { postId, api, today } })
    await flushPromises()
    expect(wrapper.find('[role="status"]').exists()).toBe(true)

    answer({ status: 0 })
    await flushPromises()
    expect(wrapper.find('[data-testid="stats-error"]').exists()).toBe(true)

    await wrapper.get('[data-testid="stats-error"] button').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="stats-totals"]').exists()).toBe(true)
  })

  it('tells someone else that only the author sees the statistics, and a missing post apart', async () => {
    expect(
      (await mountStats(fakeApi({ status: 403 }))).find('[data-testid="stats-forbidden"]').exists(),
    ).toBe(true)
    expect(
      (await mountStats(fakeApi({ status: 404 }))).find('[data-testid="stats-not-found"]').exists(),
    ).toBe(true)
  })
})
