import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import BlogRating, { type BlogRatingState } from '../../components/rating/BlogRating.vue'
import { placeChange, ratingPath, ratingPeriodOf, type RatedBlog } from '../../api/blog-rating'

// The top of blogs (E14-04, ADR-0206): the rows with the place, its change and «Подписаться», the switch of the period
// and the states. The page against the fake API is in e2e/blog-rating.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const anna: RatedBlog = {
  place: 1,
  previousPlace: 3,
  rating: 1250,
  posts: 4,
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  subscribed: false,
  own: false,
}
const blog = (place: number, previousPlace: number | null, rest: Partial<RatedBlog> = {}): RatedBlog => ({
  ...anna,
  id: `blog-${place}`,
  place,
  previousPlace,
  ...rest,
})

function mountRating(state: BlogRatingState, props: Partial<InstanceType<typeof BlogRating>['$props']> = {}) {
  return mount(BlogRating, { props: { period: 'month', state, ...props }, global: { stubs } })
}

describe('the period and the change of place', () => {
  it('reads the period of an address, a month for anything unknown', () => {
    expect(ratingPeriodOf('week')).toBe('week')
    expect(ratingPeriodOf('year')).toBe('month')
    expect(ratingPeriodOf(undefined)).toBe('month')
    expect(ratingPath('month')).toBe('/rating')
    expect(ratingPath('week')).toBe('/rating?period=week')
  })

  it('compares the place with the one before', () => {
    expect(placeChange({ place: 1, previousPlace: 3 })).toEqual({ kind: 'up', by: 2 })
    expect(placeChange({ place: 4, previousPlace: 3 })).toEqual({ kind: 'down', by: 1 })
    expect(placeChange({ place: 2, previousPlace: 2 })).toEqual({ kind: 'same' })
    expect(placeChange({ place: 2, previousPlace: null })).toEqual({ kind: 'new' })
  })
})

describe('BlogRating', () => {
  it('shows the place, its change in a sign and in words, the rating and the blog', () => {
    const w = mountRating({
      status: 'found',
      blogs: [anna, blog(2, 1), blog(3, 3), blog(4, null)],
      hasMore: false,
    })
    const changes = w.findAll('[data-testid="rated-blog-change"]')
    expect(w.findAll('[data-testid="rated-blog-place"]').map((p) => p.text())).toEqual(['1', '2', '3', '4'])
    expect(changes.map((c) => c.get('[aria-hidden]').text())).toEqual(['▲ 2', '▼ 1', '—', 'новый'])
    expect(changes.map((c) => c.get('.visually-hidden').text())).toEqual([
      'Выше на 2 места',
      'Ниже на 1 место',
      'Место не изменилось',
      'Не было в рейтинге за прошлый период',
    ])
    const first = w.get('[data-testid="rated-blog"]')
    expect(first.get('a').attributes('href')).toBe('/u/anna')
    expect(first.get('[data-testid="rated-blog-score"]').text()).toMatch(/^Рейтинг 1\s250$/)
    expect(w.find('[data-testid="blog-rating-more"]').exists()).toBe(false)
  })

  it('has «Подписаться» in every row but the reader’s own', async () => {
    const w = mountRating(
      {
        status: 'found',
        blogs: [anna, blog(2, 2, { subscribed: true }), blog(3, 3, { own: true })],
        hasMore: false,
      },
      { busy: ['blog-2'] },
    )
    const buttons = w.findAll('[data-testid="rated-blog-subscribe"]')
    expect(buttons.map((b) => b.text())).toEqual(['Подписаться', 'Вы подписаны'])
    expect(buttons[1]!.attributes('aria-pressed')).toBe('true')
    expect(buttons[1]!.attributes('aria-disabled')).toBe('true')
    await buttons[0]!.trigger('click')
    expect(w.emitted('toggle')).toEqual([[anna]])
  })

  it('marks the shown period and links to the other', () => {
    const w = mountRating({ status: 'loading' }, { period: 'week' })
    const links = w.findAll('nav a')
    expect(links.map((l) => [l.text(), l.attributes('href'), l.attributes('aria-current')])).toEqual([
      ['За месяц', '/rating', undefined],
      ['За неделю', '/rating?period=week', 'page'],
    ])
    expect(w.text()).toContain('за 7 дней')
  })

  it('shows the loading, the empty and the failed state', async () => {
    expect(mountRating({ status: 'loading' }).find('[data-testid="blog-rating-loading"]').exists()).toBe(true)
    expect(mountRating({ status: 'found', blogs: [], hasMore: false }).text()).toContain('рейтинга пока нет')
    const failed = mountRating({ status: 'error' })
    expect(failed.text()).toContain('Не удалось загрузить рейтинг.')
    await failed.get('[data-testid="blog-rating-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })

  it('reads more, also after a failure', async () => {
    const w = mountRating({ status: 'found', blogs: [anna], hasMore: true })
    const more = w.get('[data-testid="blog-rating-more"]')
    expect(more.text()).toBe('Показать ещё')
    await more.trigger('click')
    expect(w.emitted('more')).toHaveLength(1)
    await w.setProps({ moreFailed: true })
    expect(w.get('[role="alert"]').text()).toContain('Не удалось загрузить ещё')
    expect(more.text()).toBe('Повторить')
  })
})
