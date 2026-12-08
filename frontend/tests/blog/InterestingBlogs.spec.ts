// E14-07 (#216, ADR-0233): the widget «Интересные блоги» of the right column without a page — who is asked, the state
// from the read, the rows with their link and «Подписаться», and the widget's states in the column. The shared marks:
// tests/blog/post-subscriptions.spec.ts; the pages against the fake API: e2e/interesting-blogs.spec.ts.
import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import { createApiClient } from '../../api/client'
import { loadInterestingBlogs, type InterestingBlog } from '../../api/interesting-blogs'
import InterestingBlogList from '../../components/blog/InterestingBlogList.vue'
import ShellAside from '../../components/shell/ShellAside.vue'
import type { BlogSubscriptions } from '../../composables/useBlogSubscriptions'
import { interestingBlogsState } from '../../composables/useInterestingBlogs'
import { global } from '../shell/fixtures'

const darya: InterestingBlog = {
  id: 'darya-id',
  type: 'personal',
  name: 'Дарья',
  nickname: 'darya',
  avatarSources: [],
  rating: 1200,
}
const unnamed: InterestingBlog = { ...darya, id: 'unnamed-id', name: null, nickname: null, rating: 3 }

describe('loadInterestingBlogs', () => {
  const answering = (fetch: (request: Request) => Promise<Response>) =>
    createApiClient({ baseUrl: 'http://api.test', fetch })

  it('asks for five blogs', async () => {
    const fetch = vi.fn(async (_: Request) => Response.json({ blogs: [darya] }))
    expect(await loadInterestingBlogs(answering(fetch))).toEqual([darya])
    expect(fetch.mock.calls[0]![0].url).toBe('http://api.test/api/v1/rating/blogs/interesting?limit=5')
  })

  it('gives nothing on a failure', async () => {
    expect(await loadInterestingBlogs(answering(async () => Response.json({}, { status: 500 })))).toBeNull()
    expect(await loadInterestingBlogs(answering(() => Promise.reject(new Error('offline'))))).toBeNull()
  })
})

describe('interestingBlogsState', () => {
  it('follows the read', () => {
    expect(interestingBlogsState('idle', null)).toBe('loading')
    expect(interestingBlogsState('pending', [darya])).toBe('loading')
    // The column is not on the screen yet: nothing was asked.
    expect(interestingBlogsState('success', null)).toBe('loading')
    expect(interestingBlogsState('error', null)).toBe('error')
    expect(interestingBlogsState('success', [])).toBe('empty')
    expect(interestingBlogsState('success', [darya])).toBe('ready')
  })
})

describe('InterestingBlogList', () => {
  it('links each blog with its rating and keeps a subscribed one in its place', async () => {
    const followed = ref<string[]>([])
    const toggle = vi.fn((id: string) => void followed.value.push(id))
    const subscriptions = {
      of: (id: string) => ({ subscribed: followed.value.includes(id), canSubscribe: true }),
      isBusy: () => false,
      toggle,
    } as unknown as BlogSubscriptions
    const list = mount(InterestingBlogList, { props: { blogs: [darya, unnamed], subscriptions }, global })
    expect(list.findAll('a').map((a) => a.attributes('href'))).toEqual(['/u/darya', '/u/unnamed-id'])
    expect(list.get('a').text()).toContain('Дарья')
    expect(list.get('a').text()).toMatch(/Рейтинг 1\s?200/u)
    const button = list.get('[data-testid="interesting-blog-subscribe"]')
    expect(button.attributes('aria-label')).toBe('Подписаться на «Дарья»')
    await button.trigger('click')
    expect(toggle).toHaveBeenCalledWith('darya-id')
    expect(button.text()).toBe('Вы подписаны')
    expect(list.findAll('[data-testid="interesting-blog"]')).toHaveLength(2)
  })
})

describe('ShellAside with the interesting blogs', () => {
  const widget = (blogsState: 'loading' | 'error' | 'empty' | 'ready') =>
    mount(ShellAside, {
      props: { blogsState },
      global,
      slots: { blogs: '<p data-testid="slotted">Блоги</p>' },
    }).findAll('section')[1]!

  it('shows the skeleton, the error, the empty text and the blogs', () => {
    expect(widget('loading').find('[data-testid="widget-skeleton"]').exists()).toBe(true)
    expect(widget('error').get('[role="alert"]').text()).toContain('Не удалось загрузить')
    expect(widget('empty').text()).toContain('Здесь появятся блоги, на которые стоит подписаться')
    expect(widget('ready').find('[data-testid="slotted"]').exists()).toBe(true)
  })
})
