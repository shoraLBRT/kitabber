import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import BlogAchievements from '../../components/blog/BlogAchievements.vue'
import BlogView from '../../components/blog/BlogView.vue'
import { loadBlogAchievements, type Achievement } from '../../api/achievements'
import type { ApiClient } from '../../api/client'
import type { Profile } from '../../api/profiles'

// The showcase of achievements of a personal blog (E16-14, ADR-0260): its states, its place in the blog's header and the
// call behind it; the page against the fake API in both profiles is in e2e/achievements.spec.ts.
const first: Achievement = {
  key: 'first-post',
  title: 'Первая статья',
  description: 'Опубликовал первый пост.',
  awardedAt: '2026-11-20T10:00:00Z',
}
const series: Achievement = {
  key: 'posts-10',
  title: 'Серия публикаций',
  description: 'Опубликовал 10 постов.',
  awardedAt: '2026-12-01T10:00:00Z',
}

describe('BlogAchievements', () => {
  it('lists the earned achievements in the given order with what and when', () => {
    const wrapper = mount(BlogAchievements, { props: { state: { status: 'found', items: [first, series] } } })

    expect(wrapper.find('h2').text()).toBe('Ачивки')
    const items = wrapper.findAll('[data-testid="blog-achievement"]')
    expect(items.map((item) => item.find('.achievements__name').text())).toEqual([
      'Первая статья',
      'Серия публикаций',
    ])
    expect(items[0]!.text()).toContain('Опубликовал первый пост.')
    expect(items[0]!.text()).toContain('Получена 20 ноября 2026')
  })

  it('says there are none yet when the list is empty', () => {
    const wrapper = mount(BlogAchievements, { props: { state: { status: 'found', items: [] } } })

    expect(wrapper.find('[data-testid="blog-achievements-empty"]').exists()).toBe(true)
    expect(wrapper.findAll('[data-testid="blog-achievement"]')).toHaveLength(0)
  })

  it('is busy while loading', () => {
    const wrapper = mount(BlogAchievements, { props: { state: { status: 'loading' } } })

    expect(wrapper.attributes('aria-busy')).toBe('true')
    expect(wrapper.find('[role="status"]').text()).toBe('Загрузка ачивок')
  })

  it('offers a retry after a failure', async () => {
    const wrapper = mount(BlogAchievements, { props: { state: { status: 'error' } } })

    expect(wrapper.find('[data-testid="blog-achievements-error"]').text()).toContain(
      'Не удалось загрузить ачивки.',
    )
    await wrapper.find('button').trigger('click')
    expect(wrapper.emitted('retry')).toHaveLength(1)
  })
})

describe('BlogView with achievements', () => {
  const profile = {
    id: '0195f3a0-0000-7000-8000-0000000000b1',
    type: 'personal',
    name: 'Анна',
    nickname: 'anna',
    description: null,
    registeredAt: null,
    avatarId: null,
    avatarUrl: null,
    avatarSources: [],
    verified: false,
    subscriberCount: 0,
    subscribed: false,
    blocked: false,
    onboardingPending: false,
    notifyNewPosts: false,
    hidden: false,
    noIndex: false,
    cover: null,
  } as Profile
  const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

  it('shows the showcase in a personal blog and passes the retry on', async () => {
    const wrapper = mount(BlogView, {
      props: {
        state: { status: 'found', profile, owner: true },
        base: '/u/anna',
        tab: 'posts',
        achievements: { status: 'error' },
      },
      global: { stubs },
    })

    await wrapper.find('[data-testid="blog-achievements-error"] button').trigger('click')
    expect(wrapper.emitted('retryAchievements')).toHaveLength(1)
  })

  it('shows no showcase to a visitor, without the state or in a topic', () => {
    const visitor = mount(BlogView, {
      props: {
        state: { status: 'found', profile, owner: false },
        base: '/u/anna',
        tab: 'posts',
        achievements: { status: 'found', items: [first] },
      },
      global: { stubs },
    })
    expect(visitor.find('[data-testid="blog-achievements"]').exists()).toBe(false)

    const plain = mount(BlogView, {
      props: { state: { status: 'found', profile, owner: true }, base: '/u/anna', tab: 'posts' },
      global: { stubs },
    })
    expect(plain.find('[data-testid="blog-achievements"]').exists()).toBe(false)

    const topic = mount(BlogView, {
      props: {
        state: { status: 'found', profile: { ...profile, type: 'topic' }, owner: true },
        base: '/u/books',
        tab: 'posts',
        achievements: { status: 'found', items: [first] },
      },
      global: { stubs },
    })
    expect(topic.find('[data-testid="blog-achievements"]').exists()).toBe(false)
  })
})

describe('loadBlogAchievements', () => {
  const client = (status: number, body: unknown) =>
    ({
      GET: vi.fn().mockResolvedValue({
        data: status === 200 ? body : undefined,
        error: status === 200 ? undefined : body,
        response: new Response(null, { status }),
      }),
    }) as unknown as ApiClient

  it('reads the list and a failure', async () => {
    const ok = client(200, { items: [first] })
    expect(await loadBlogAchievements(ok, profileId)).toEqual({ status: 'found', items: [first] })
    expect(ok.GET).toHaveBeenCalledWith('/api/v1/achievements/blogs/{blogId}', {
      params: { path: { blogId: profileId } },
    })
    expect(await loadBlogAchievements(client(403, { code: 'achievements.not_owner' }), profileId)).toEqual({
      status: 'error',
    })
    expect(await loadBlogAchievements(client(500, {}), profileId)).toEqual({ status: 'error' })
  })
})

const profileId = '0195f3a0-0000-7000-8000-0000000000b1'
