import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import RecommendedPosts from '../../components/rating/RecommendedPosts.vue'
import type { ApiClient } from '../../api/client'
import { loadRecommendedPosts, withBlogSubscription, type RecommendedPost } from '../../api/recommended-posts'

// The recommended posts of the section «Рейтинг» (E14-06, ADR-0221): the rows with «Подписаться», the words about what the
// list is made from, the link to the rules and the states. The page against the fake API is in e2e/recommended-posts.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const books = {
  id: 'books-id',
  type: 'topic',
  name: 'Книги',
  nickname: 'books',
  avatarSources: [],
  verified: false,
}
const anna = {
  id: 'anna-id',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}

const row = (id: string, blog: typeof books, subscribed = false): RecommendedPost => ({
  post: {
    id,
    state: 'shown',
    title: `Пост ${id}`,
    slug: null,
    blog,
    author: anna,
    image: null,
    excerpt: '',
    publishedAt: '2026-12-08T10:00:00Z',
    authorAccountId: null,
  },
  subscribed,
})

const items = [row('1', books), row('2', anna, true), row('3', books)]

const mountPosts = (props: InstanceType<typeof RecommendedPosts>['$props']) =>
  mount(RecommendedPosts, { props, global: { stubs } })

describe('loadRecommendedPosts', () => {
  it('gives the list of the API and an error when there is none', async () => {
    const list = { items, personal: true }
    const GET = vi
      .fn()
      .mockResolvedValueOnce({ data: list })
      .mockResolvedValueOnce({})
      .mockRejectedValueOnce(1)
    const api = { GET } as unknown as ApiClient
    expect(await loadRecommendedPosts(api)).toEqual({ status: 'found', list })
    expect(await loadRecommendedPosts(api)).toEqual({ status: 'error' })
    expect(await loadRecommendedPosts(api)).toEqual({ status: 'error' })
    expect(GET).toHaveBeenCalledWith('/api/v1/recommendations')
  })
})

describe('withBlogSubscription', () => {
  it('marks every post of the blog or topic and no other', () => {
    expect(withBlogSubscription(items, 'books-id', true).map((i) => i.subscribed)).toEqual([true, true, true])
    expect(withBlogSubscription(items, 'anna-id', false).map((i) => i.subscribed)).toEqual([
      false,
      false,
      false,
    ])
  })
})

describe('RecommendedPosts', () => {
  it('shows the posts as they came, each with its topic or blog and «Подписаться»', async () => {
    const w = mountPosts({ state: { status: 'found', list: { items, personal: true } }, busy: ['anna-id'] })
    expect(w.findAll('[data-testid="embedded-post-title"]').map((e) => e.text())).toEqual([
      'Пост 1',
      'Пост 2',
      'Пост 3',
    ])
    expect(
      w.findAll('[data-testid="recommended-post-blog"]').map((e) => [e.text(), e.attributes('href')]),
    ).toEqual([
      ['Книги', '/books'],
      ['Анна', '/u/anna'],
      ['Книги', '/books'],
    ])
    const buttons = w.findAll('[data-testid="recommended-post-subscribe"]')
    expect(buttons.map((b) => [b.text(), b.attributes('aria-pressed')])).toEqual([
      ['Подписаться', 'false'],
      ['Вы подписаны', 'true'],
      ['Подписаться', 'false'],
    ])
    expect(buttons[1]!.attributes('aria-disabled')).toBe('true')
    await buttons[0]!.trigger('click')
    expect(w.emitted('toggle')).toEqual([[{ id: 'books-id', subscribed: false }]])
  })

  it('says what the list is made from and links to the rules in every state', async () => {
    const w = mountPosts({ state: { status: 'found', list: { items, personal: true } } })
    const hint = () => w.get('[data-testid="recommended-posts-hint"]').text()
    expect(hint()).toContain('по вашим подпискам')
    await w.setProps({ state: { status: 'found', list: { items, personal: false } } })
    expect(hint()).toContain('популярные посты')
    for (const state of [{ status: 'loading' }, { status: 'error' }] as const) {
      await w.setProps({ state })
      expect(w.get('[data-testid="recommended-posts-rules"]').attributes('href')).toBe('/recommendations')
      expect(w.find('[data-testid="recommended-posts-hint"]').exists()).toBe(false)
    }
  })

  it('shows the loading, the empty and the failed state', async () => {
    expect(
      mountPosts({ state: { status: 'loading' } })
        .find('[data-testid="recommended-posts-loading"]')
        .exists(),
    ).toBe(true)
    expect(
      mountPosts({ state: { status: 'found', list: { items: [], personal: false } } })
        .get('[data-testid="recommended-posts-empty"]')
        .text(),
    ).toContain('Рекомендовать пока нечего')
    const failed = mountPosts({ state: { status: 'error' } })
    expect(failed.text()).toContain('Не удалось загрузить рекомендации.')
    await failed.get('[data-testid="recommended-posts-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })
})
