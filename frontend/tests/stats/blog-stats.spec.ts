import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import BlogStats from '../../components/stats/BlogStats.vue'
import {
  blogStatsDaysCsv,
  blogStatsFileName,
  blogStatsPath,
  blogStatsTopCsv,
  type BlogStats as Stats,
  type BlogStatsApi,
} from '../../api/blog-stats'
import { presetPeriod, type StatsOutcome } from '../../api/post-stats'

// The statistics of a blog (E16-20, FR-STATS, ADR-0252): the chart and the table by day, the subscribers, the top posts,
// the CSV files and every state of the page. Who may see them and the counting are tested on the server
// (BlogStatsApiTests); the page against the fake API in both profiles in e2e/blog-stats.spec.ts.
const blogId = '0195f3a0-0000-7000-8000-0000000000b1'
const today = '2026-12-10'
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

function stats(overrides: Partial<Stats> = {}): Stats {
  return {
    blogId,
    kind: 'personal',
    from: '2026-12-09',
    to: today,
    available: true,
    impressions: 50,
    opens: 12,
    readThroughs: 3,
    subscribers: 40,
    newSubscribers: 2,
    days: [
      { day: '2026-12-09', impressions: 20, opens: 4, readThroughs: 1, newSubscribers: 0 },
      { day: '2026-12-10', impressions: 30, opens: 8, readThroughs: 2, newSubscribers: 2 },
    ],
    topPosts: [
      {
        postId: '0195f3a0-0000-7000-8000-0000000000f1',
        title: 'Про котов',
        publishedAt: '2026-11-20T10:00:00Z',
        impressions: 30,
        opens: 9,
        readThroughs: 2,
      },
      {
        postId: '0195f3a0-0000-7000-8000-0000000000f2',
        title: null,
        publishedAt: null,
        impressions: 20,
        opens: 3,
        readThroughs: 1,
      },
    ],
    ...overrides,
  }
}

function fakeApi(...answers: StatsOutcome[]): BlogStatsApi & { get: ReturnType<typeof vi.fn> } {
  const queue = [...answers]
  return { get: vi.fn(async () => queue.shift() ?? answers.at(-1)!) }
}

async function mountStats(api: BlogStatsApi, save?: (name: string, text: string) => void) {
  const wrapper = mount(BlogStats, { props: { blogId, api, today, save }, global: { stubs } })
  await flushPromises()
  return wrapper
}

describe('BlogStats', () => {
  it('shows the totals, the chart by day, the top posts and the days for the last 30 days', async () => {
    const api = fakeApi({ status: 200, body: stats() })
    const wrapper = await mountStats(api)

    expect(api.get).toHaveBeenCalledWith(blogId, presetPeriod(30, today))
    expect(wrapper.get('h1').text()).toBe('Статистика блога')
    expect(wrapper.get('[data-testid="stats-opens"]').text()).toBe('12')
    expect(wrapper.get('[data-testid="stats-subscribers"]').text()).toBe('40')
    expect(wrapper.get('[data-testid="stats-new-subscribers"]').text()).toBe('2')

    const chart = wrapper.get('[data-testid="stats-chart"]')
    expect(chart.get('svg').attributes('aria-label')).toBe(
      'Открытия постов по дням: всего 12 за период, больше всего за день — 8.',
    )
    const bars = chart.findAll('rect')
    expect(bars.map((bar) => bar.attributes('data-day'))).toEqual(['2026-12-09', '2026-12-10'])
    expect(Number(bars[1]!.attributes('height'))).toBe(100)
    expect(Number(bars[0]!.attributes('height'))).toBe(50)

    const top = wrapper.findAll('[data-testid="stats-top"] tbody tr')
    expect(top).toHaveLength(2)
    expect(top[0]!.text()).toContain('Про котов')
    expect(top[0]!.get('a').attributes('href')).toBe('/stats/0195f3a0-0000-7000-8000-0000000000f1')
    expect(top[1]!.text()).toContain('Пост без заголовка')

    const days = wrapper.findAll('[data-testid="stats-days"] tbody tr')
    expect(days).toHaveLength(2)
    expect(days[0]!.text()).toContain('10 дек')
  })

  it('names a topic and does not lead to the statistics of posts its owner may not have written', async () => {
    const wrapper = await mountStats(fakeApi({ status: 200, body: stats({ kind: 'topic' }) }))

    expect(wrapper.get('h1').text()).toBe('Статистика темы')
    expect(wrapper.find('[data-testid="stats-top"] a').exists()).toBe(false)
  })

  it('reads another period', async () => {
    const api = fakeApi({ status: 200, body: stats() })
    const wrapper = await mountStats(api)

    await wrapper.get('[data-testid="stats-preset-90"]').trigger('click')
    await flushPromises()
    expect(api.get).toHaveBeenLastCalledWith(blogId, presetPeriod(90, today))
  })

  it('downloads the days and the top posts as CSV', async () => {
    const save = vi.fn()
    const wrapper = await mountStats(fakeApi({ status: 200, body: stats() }), save)

    await wrapper.get('[data-testid="stats-download-days"]').trigger('click')
    await wrapper.get('[data-testid="stats-download-top"]').trigger('click')

    expect(save.mock.calls[0]![0]).toBe('blog-stats-days-2026-12-09-2026-12-10.csv')
    expect(save.mock.calls[0]![1]).toBe(
      '\uFEFFДень;Открытия;Показы в лентах;Дочитывания;Новые подписчики\r\n' +
        '2026-12-09;4;20;1;0\r\n2026-12-10;8;30;2;2\r\n',
    )
    expect(save.mock.calls[1]![0]).toBe('blog-stats-top-posts-2026-12-09-2026-12-10.csv')
    expect(save.mock.calls[1]![1]).toContain(
      '1;Про котов;2026-11-20;9;30;2;0195f3a0-0000-7000-8000-0000000000f1',
    )
  })

  it('says when the period had no openings, and still offers the days', async () => {
    const empty = stats({
      impressions: 0,
      opens: 0,
      readThroughs: 0,
      topPosts: [],
      days: [{ day: today, impressions: 0, opens: 0, readThroughs: 0, newSubscribers: 0 }],
    })
    const wrapper = await mountStats(fakeApi({ status: 200, body: empty }))

    expect(wrapper.find('[data-testid="stats-empty"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="stats-chart"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="stats-download-days"]').exists()).toBe(true)
  })

  it('says the views are unavailable and still shows the subscribers', async () => {
    const wrapper = await mountStats(
      fakeApi({
        status: 200,
        body: stats({ available: false, impressions: 0, opens: 0, readThroughs: 0, topPosts: [] }),
      }),
    )

    expect(wrapper.find('[data-testid="stats-unavailable"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="stats-empty"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="stats-chart"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="stats-subscribers"]').text()).toBe('40')
  })

  it('shows the loading state, then an error with a retry', async () => {
    let answer: (value: StatsOutcome) => void = () => {}
    const api = fakeApi({ status: 200, body: stats() })
    api.get.mockImplementationOnce(() => new Promise<StatsOutcome>((resolve) => (answer = resolve)))
    const wrapper = mount(BlogStats, { props: { blogId, api, today }, global: { stubs } })
    await flushPromises()
    expect(wrapper.find('[role="status"]').exists()).toBe(true)

    answer({ status: 0 })
    await flushPromises()
    expect(wrapper.find('[data-testid="stats-error"]').exists()).toBe(true)

    await wrapper.get('[data-testid="stats-error"] button').trigger('click')
    await flushPromises()
    expect(api.get).toHaveBeenLastCalledWith(blogId, presetPeriod(30, today))
    expect(wrapper.find('[data-testid="stats-totals"]').exists()).toBe(true)
  })

  it('tells someone else that only the owner sees the statistics, and a missing blog apart', async () => {
    expect(
      (await mountStats(fakeApi({ status: 403 }))).find('[data-testid="stats-forbidden"]').exists(),
    ).toBe(true)
    expect(
      (await mountStats(fakeApi({ status: 404 }))).find('[data-testid="stats-not-found"]').exists(),
    ).toBe(true)
  })
})

describe('the CSV of the blog statistics', () => {
  it('quotes what holds a separator and makes a formula text', () => {
    const text = blogStatsTopCsv(
      stats({
        topPosts: [
          {
            postId: 'p',
            title: '=HYPERLINK("x"); 1',
            publishedAt: null,
            impressions: 1,
            opens: 1,
            readThroughs: 0,
          },
        ],
      }),
      ['a'],
    )
    expect(text).toBe('\uFEFFa\r\n1;"\'=HYPERLINK(""x""); 1";;1;1;0;p\r\n')
  })

  it('names the file by the period and the page by the blog', () => {
    expect(blogStatsFileName('days', stats())).toBe('blog-stats-days-2026-12-09-2026-12-10.csv')
    expect(blogStatsDaysCsv(stats({ days: [] }), ['День'])).toBe('\uFEFFДень\r\n')
    expect(blogStatsPath(blogId)).toBe(`/stats/blog/${blogId}`)
  })
})
