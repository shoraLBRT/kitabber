import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PostRecommendations from '../../components/post/PostRecommendations.vue'
import { createApiClient } from '../../api/client'
import { loadRecommendations, type RecommendationCard } from '../../api/recommendations'

// «Читайте также» under a post (E07-12, ADR-0211): the block's states, when it is read, and reading it from the API. The
// choice of the posts is the backend's (RecommendationRulesTests, PostRecommendationApiTests); both profiles against the
// fake API are in e2e/recommendations.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const postId = '0195f3a0-0000-7000-8000-0000000000c1'
const anna = {
  id: 'b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}

const card = (id: string): RecommendationCard => ({
  id,
  state: 'shown',
  title: `Пост ${id}`,
  slug: null,
  blog: anna,
  author: anna,
  image: null,
  excerpt: 'Текст.',
  publishedAt: '2026-12-01T10:00:00Z',
  authorAccountId: 'a1',
})

// Without an observer the block is read at once.
function mountBlock(fetch: ReturnType<typeof vi.fn>, observer?: unknown) {
  vi.stubGlobal('IntersectionObserver', observer)
  vi.stubGlobal('$fetch', fetch)
  return mount(PostRecommendations, { props: { postId }, global: { stubs }, attachTo: document.body })
}

afterEach(() => {
  vi.unstubAllGlobals()
  document.body.innerHTML = ''
})

describe('«Читайте также»', () => {
  it('показывает скелетон, затем карточки ссылками на посты', async () => {
    const fetch = vi.fn(async () => ({ items: [card('r1'), card('r2'), card('r3')] }))
    const block = mountBlock(fetch)
    expect(block.find('[data-testid="recommendations-loading"]').attributes('aria-busy')).toBe('true')

    await flushPromises()

    expect(fetch).toHaveBeenCalledExactlyOnceWith('/bff/recommendations', { query: { postId } })
    expect(block.find('h2').text()).toBe('Читайте также')
    expect(block.find('[data-testid="recommendations-loading"]').exists()).toBe(false)
    expect(block.findAll('[data-testid="recommendation"] a').map((a) => a.attributes('href'))).toEqual([
      '/u/anna/r1',
      '/u/anna/r2',
      '/u/anna/r3',
    ])
  })

  it('без рекомендаций блока нет', async () => {
    const block = mountBlock(vi.fn(async () => ({ items: [] })))
    await flushPromises()
    expect(block.find('[data-testid="recommendations"]').exists()).toBe(false)
  })

  it('после сбоя «Повторить» читает блок снова и отдаёт фокус первой карточке', async () => {
    const fetch = vi
      .fn()
      .mockRejectedValueOnce(new Error('502'))
      .mockResolvedValueOnce({ items: [card('r1'), card('r2'), card('r3')] })
    const block = mountBlock(fetch)
    await flushPromises()
    const error = block.find('[data-testid="recommendations-error"]')
    expect(error.text()).toContain('Не удалось загрузить рекомендации.')

    const retry = error.find('button')
    retry.element.focus()
    await retry.trigger('click')
    await flushPromises()

    expect(block.findAll('[data-testid="recommendation"]')).toHaveLength(3)
    expect(document.activeElement?.getAttribute('href')).toBe('/u/anna/r1')
  })

  it('читается, только когда подходит к экрану', async () => {
    let come: (entries: { isIntersecting: boolean }[]) => void = () => {}
    class Observer {
      constructor(callback: typeof come) {
        come = callback
      }
      observe() {}
      disconnect() {}
    }
    const fetch = vi.fn(async () => ({ items: [] }))
    mountBlock(fetch, Observer)
    come([{ isIntersecting: false }])
    expect(fetch).not.toHaveBeenCalled()
    come([{ isIntersecting: true }])
    expect(fetch).toHaveBeenCalledOnce()
  })

  it('берёт рекомендации поста у API, а сбой отдаёт как null', async () => {
    const answer = { items: [card('r1')] }
    const fetch = vi.fn(async () => Response.json(answer))
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })

    expect(await loadRecommendations(client, postId)).toEqual(answer)
    const [request] = fetch.mock.calls[0] as unknown as [Request]
    expect(new URL(request.url).pathname).toBe(`/api/v1/posts/${postId}/recommendations`)

    const refusing = createApiClient({
      baseUrl: 'http://api.test',
      fetch: async () => new Response(null, { status: 502 }),
    })
    const broken = createApiClient({
      baseUrl: 'http://api.test',
      fetch: () => Promise.reject(new Error('net')),
    })
    expect(await loadRecommendations(refusing, postId)).toBeNull()
    expect(await loadRecommendations(broken, postId)).toBeNull()
  })
})
