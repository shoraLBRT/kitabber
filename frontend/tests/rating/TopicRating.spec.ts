import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import RatingShell from '../../components/rating/RatingShell.vue'
import TopicRating, { type TopicRatingState } from '../../components/rating/TopicRating.vue'
import type { ApiClient } from '../../api/client'
import { topicOrderOf, topicRatingPath, withSubscription } from '../../api/topic-rating'
import { loadTopicCatalog, type TopicCard } from '../../api/topics'

// The topics of the section «Рейтинг» (E14-05, ADR-0220): the orders, the rows with «Подписаться», the states and the
// links between the lists of the section. The page against the fake API is in e2e/topic-rating.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const books: TopicCard = {
  id: 'books-id',
  name: 'Книги',
  nickname: 'books',
  description: null,
  subscriberCount: 41,
  recentPostCount: 3,
  subscribed: false,
}
const science: TopicCard = {
  ...books,
  id: 'science-id',
  name: 'Наука',
  nickname: 'science',
  subscriberCount: 1,
  recentPostCount: 12,
  subscribed: true,
}

function mountRating(
  state: TopicRatingState,
  props: Partial<InstanceType<typeof TopicRating>['$props']> = {},
) {
  return mount(TopicRating, { props: { order: 'subscribers', state, ...props }, global: { stubs } })
}

describe('the order of the topics', () => {
  it('is read from the address, by subscribers for anything unknown', () => {
    expect(topicOrderOf('activity')).toBe('activity')
    expect(topicOrderOf('rating')).toBe('subscribers')
    expect(topicOrderOf(undefined)).toBe('subscribers')
    expect(topicRatingPath('subscribers')).toBe('/rating/topics')
    expect(topicRatingPath('activity')).toBe('/rating/topics?order=activity')
  })

  it('goes to the API, the default one unsaid', async () => {
    const GET = vi.fn(async () => ({ data: { items: [], nextCursor: null } }))
    const api = { GET } as unknown as ApiClient
    await loadTopicCatalog(api, '', 'next', 'activity')
    await loadTopicCatalog(api, '')
    expect(GET.mock.calls).toEqual([
      ['/api/v1/topics/catalog', { params: { query: { order: 'activity', cursor: 'next' } } }],
      ['/api/v1/topics/catalog', { params: { query: {} } }],
    ])
  })
})

describe('withSubscription', () => {
  it('counts the reader among the subscribers once', () => {
    expect(withSubscription(books, true)).toMatchObject({ subscribed: true, subscriberCount: 42 })
    expect(withSubscription(science, true)).toBe(science)
    expect(withSubscription(science, false)).toMatchObject({ subscribed: false, subscriberCount: 0 })
  })
})

describe('TopicRating', () => {
  it('shows the topics as they came with their subscribers and posts', () => {
    const w = mountRating({ status: 'found', topics: [books, science], hasMore: false })
    const rows = w.findAll('[data-testid="rated-topic"]')
    expect(rows.map((r) => r.get('[data-testid="rated-topic-name"]').text())).toEqual(['Книги', 'Наука'])
    expect(rows.map((r) => r.get('a').attributes('href'))).toEqual(['/books', '/science'])
    expect(w.findAll('[data-testid="rated-topic-subscribers"]').map((c) => c.text())).toEqual([
      '41 подписчик',
      '1 подписчик',
    ])
    expect(w.findAll('[data-testid="rated-topic-posts"]').map((c) => c.text())).toEqual([
      '3 поста за 30 дней',
      '12 постов за 30 дней',
    ])
    expect(w.find('[data-testid="topic-rating-more"]').exists()).toBe(false)
  })

  it('has «Подписаться» in every row', async () => {
    const w = mountRating(
      { status: 'found', topics: [books, science], hasMore: false },
      { busy: ['science-id'] },
    )
    const buttons = w.findAll('[data-testid="rated-topic-subscribe"]')
    expect(buttons.map((b) => [b.text(), b.attributes('aria-pressed')])).toEqual([
      ['Подписаться', 'false'],
      ['Вы подписаны', 'true'],
    ])
    expect(buttons[1]!.attributes('aria-disabled')).toBe('true')
    await buttons[0]!.trigger('click')
    expect(w.emitted('toggle')).toEqual([[books]])
  })

  it('marks the shown order, links to the other and says what activity is', () => {
    const w = mountRating({ status: 'loading' }, { order: 'activity' })
    expect(
      w.findAll('nav a').map((l) => [l.text(), l.attributes('href'), l.attributes('aria-current')]),
    ).toEqual([
      ['По подписчикам', '/rating/topics', undefined],
      ['По активности', '/rating/topics?order=activity', 'page'],
    ])
    expect(w.text()).toContain('за 30 дней вышло больше постов')
  })

  it('shows the loading, the empty and the failed state', async () => {
    expect(mountRating({ status: 'loading' }).find('[data-testid="topic-rating-loading"]').exists()).toBe(
      true,
    )
    expect(mountRating({ status: 'found', topics: [], hasMore: false }).text()).toContain('Тем пока нет.')
    const failed = mountRating({ status: 'error' })
    expect(failed.text()).toContain('Не удалось загрузить темы.')
    await failed.get('[data-testid="topic-rating-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })

  it('reads more, also after a failure', async () => {
    const w = mountRating({ status: 'found', topics: [books], hasMore: true })
    const more = w.get('[data-testid="topic-rating-more"]')
    expect(more.text()).toBe('Показать ещё')
    await more.trigger('click')
    expect(w.emitted('more')).toHaveLength(1)
    await w.setProps({ moreFailed: true })
    expect(w.get('[role="alert"]').text()).toContain('Не удалось загрузить ещё')
    expect(more.text()).toBe('Повторить')
  })
})

describe('RatingShell', () => {
  it('links the lists of the section and marks the open one; a search shows no links', async () => {
    const w = mount(RatingShell, { props: { heading: 'Рейтинг', section: 'topics' }, global: { stubs } })
    expect(
      w.findAll('nav a').map((l) => [l.text(), l.attributes('href'), l.attributes('aria-current')]),
    ).toEqual([
      ['Блоги', '/rating', undefined],
      ['Темы', '/rating/topics', 'page'],
      ['Посты', '/rating/posts', undefined],
    ])
    await w.setProps({ query: 'книги' })
    expect(w.find('nav').exists()).toBe(false)
    expect((w.get('input').element as HTMLInputElement).value).toBe('книги')
  })

  it('searches what was typed, not an empty field, and «Отмена» empties it', async () => {
    const w = mount(RatingShell, { props: { heading: 'Рейтинг', section: 'topics' }, global: { stubs } })
    await w.get('form').trigger('submit')
    expect(w.emitted('search')).toBeUndefined()
    await w.get('input').setValue('  книги   и кино ')
    await w.get('form').trigger('submit')
    expect(w.emitted('search')).toEqual([['книги и кино']])
    await w.get('[data-testid="rating-search-cancel"]').trigger('click')
    expect(w.emitted('cancel')).toHaveLength(1)
    expect((w.get('input').element as HTMLInputElement).value).toBe('')
  })
})
