import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref, type Ref } from 'vue'
import { createApiClient } from '../../api/client'
import { feedCardBlog, type FeedBlog, type FeedPost } from '../../api/feeds'
import { loadSubscriptionMarks } from '../../api/subscriptions'
import SubscribeButton from '../../components/blog/SubscribeButton.vue'
import FeedView from '../../components/feed/FeedView.vue'
import {
  blogSubscriptionsKey,
  subscribeFromPostAction,
  useBlogSubscriptions,
  useSubscriptionMarks,
  type BlogSubscriptions,
} from '../../composables/useBlogSubscriptions'
import { rememberPendingAction } from '../../utils/pending-action'

// «Подписаться» on the feed cards and in a post's header (E11-03a, ADR-0227) without a page: which blog it is about, the
// shared marks and their reading, the button's states. The pages against the fake API: e2e/post-subscriptions.spec.ts.

const blog = (id: string, type = 'personal', name: string | null = id): FeedBlog => ({
  id,
  type,
  name,
  nickname: id,
  avatarSources: [],
  verified: false,
})
const anna = blog('anna', 'personal', 'Анна')
const boris = blog('boris', 'personal', 'Борис')
const books = blog('books', 'topic', 'Книги')

const item = (id: string, author: FeedBlog | null, topic: FeedBlog | null = null, extra = {}) =>
  ({
    post: {
      id,
      title: id,
      slug: id,
      body: { version: 1, blocks: [] },
      images: {},
      mentions: {},
      readingMinutes: 0,
      viewCount: 0,
      publishedAt: '2026-12-01T10:00:00Z',
    },
    author,
    topic,
    bestComment: null,
    pinned: false,
    ...extra,
  }) as unknown as FeedPost

const marksOf = (...marks: [string, boolean, boolean][]) => ({
  blogs: marks.map(([id, subscribed, canSubscribe]) => ({ id, subscribed, canSubscribe })),
})

describe('feedCardBlog', () => {
  it('is the topic, the author without one, and the original’s of a repost', () => {
    expect(feedCardBlog(item('p', anna, books))).toEqual(books)
    expect(feedCardBlog(item('p', anna))).toEqual(anna)
    expect(feedCardBlog(item('p', null))).toBeNull()
    const repost = item('r', anna, null, { original: item('p', boris) })
    repost.post.repostOfPostId = 'p'
    expect(feedCardBlog(repost)).toEqual(boris)
  })
})

describe('loadSubscriptionMarks', () => {
  it('asks about all blogs in one request and gives nothing on a failure', async () => {
    const answering = (status: number) => {
      const fetch = vi.fn(async (_: Request) => Response.json(marksOf(['a', true, true]), { status }))
      return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
    }
    const { client, fetch } = answering(200)
    expect(await loadSubscriptionMarks(client, ['a', 'b'])).toEqual(marksOf(['a', true, true]))
    const asked = new URL(fetch.mock.calls[0]![0].url)
    expect(asked.pathname).toBe('/api/v1/subscriptions/marks')
    expect(asked.searchParams.getAll('ids')).toEqual(['a', 'b'])
    expect(await loadSubscriptionMarks(answering(500).client, ['a'])).toBeNull()
  })
})

describe('the shared subscriptions', () => {
  let account: Ref<{ signedIn: boolean }>
  let fetchMock: ReturnType<typeof vi.fn>
  let opened: string | null
  const toasts: string[] = []

  beforeEach(() => {
    account = ref({ signedIn: true })
    opened = null
    toasts.length = 0
    sessionStorage.clear()
    fetchMock = vi.fn()
    vi.stubGlobal('useAccount', () => account)
    vi.stubGlobal('useRequireAccount', () => (action: string, run: () => void) => {
      if (account.value.signedIn) run()
      else opened = action
    })
    vi.stubGlobal('useRoute', () => ({ fullPath: '/new' }))
    vi.stubGlobal('useToast', () => ({ show: (message: string) => toasts.push(message) }))
    vi.stubGlobal('refreshNuxtData', vi.fn())
    vi.stubGlobal('$fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  function store(): BlogSubscriptions {
    let made: BlogSubscriptions
    mount(defineComponent({ setup: () => ((made = useBlogSubscriptions()), () => h('div')) }))
    return made!
  }

  const done = (subscribed: boolean) => ({
    status: 'done',
    state: { subscriberCount: 1, subscribed, notifyNewPosts: false },
  })

  it('shows a press at once on every button of the blog, then the server’s answer', async () => {
    let answer: (value: unknown) => void = () => {}
    fetchMock
      .mockResolvedValueOnce(marksOf(['books', false, true]))
      .mockReturnValueOnce(new Promise((resolve) => (answer = resolve)))
    const subscriptions = store()
    expect(subscriptions.of('books')).toBeNull()
    await subscriptions.load(['books'])
    const buttons = [1, 2].map(() => mount(SubscribeButton, { props: { blog: books, subscriptions } }))
    await buttons[0]!.trigger('click')
    for (const button of buttons) {
      expect(button.attributes('aria-pressed')).toBe('true')
      expect(button.text()).toBe('Вы подписаны')
      expect(button.attributes('aria-disabled')).toBe('true')
    }
    answer(done(true))
    await flushPromises()
    expect(fetchMock).toHaveBeenLastCalledWith('/bff/subscription', {
      method: 'POST',
      body: { blogId: 'books', subscribed: true },
      keepalive: true,
    })
    expect(buttons[1]!.attributes('aria-disabled')).toBeUndefined()
    expect(buttons[1]!.attributes('aria-label')).toBe('Вы подписаны на «Книги»')
  })

  it('puts the old state back with a toast when the change fails', async () => {
    fetchMock.mockResolvedValueOnce(marksOf(['books', true, true])).mockRejectedValueOnce(new Error('x'))
    const subscriptions = store()
    await subscriptions.load(['books'])
    subscriptions.toggle('books')
    expect(subscriptions.of('books')?.subscribed).toBe(false)
    await flushPromises()
    expect(subscriptions.of('books')?.subscribed).toBe(true)
    expect(toasts).toEqual(['Не удалось изменить подписку. Попробуйте ещё раз.'])
  })

  it('does not let a read that began earlier undo a change', async () => {
    let answer: (value: unknown) => void = () => {}
    fetchMock.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)))
    const subscriptions = store()
    const reading = subscriptions.load(['books'])
    subscriptions.set('books', true)
    answer(marksOf(['books', false, true]))
    await reading
    expect(subscriptions.of('books')?.subscribed).toBe(true)
  })

  it('offers a guest every blog without reading and opens the sign-in window', async () => {
    account.value = { signedIn: false }
    const subscriptions = store()
    await subscriptions.load(['books'])
    expect(fetchMock).not.toHaveBeenCalled()
    const button = mount(SubscribeButton, { props: { blog: books, subscriptions } })
    expect(button.attributes('aria-label')).toBe('Подписаться на «Книги»')
    await button.trigger('click')
    expect(opened).toBe(subscribeFromPostAction('books'))
  })

  it('makes the subscription asked for before the sign-in, but not to one’s own blog', async () => {
    fetchMock.mockImplementation(async (url: string) =>
      url === '/bff/subscription' ? done(true) : marksOf(['books', false, true], ['anna', false, false]),
    )
    const subscriptions = store()
    rememberPendingAction(sessionStorage, subscribeFromPostAction('books'), '/new')
    await subscriptions.load(['books', 'anna'])
    expect(subscriptions.of('books')?.subscribed).toBe(true)
    fetchMock.mockClear()
    rememberPendingAction(sessionStorage, subscribeFromPostAction('anna'), '/new')
    await subscriptions.load(['books', 'anna'])
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(toasts).toEqual([])
  })

  it('takes the blogs the server offers without reading them, and keeps a press made meanwhile', async () => {
    const subscriptions = store()
    subscriptions.set('boris', true)
    await subscriptions.offer(['boris', 'books'])
    expect(subscriptions.of('boris')?.subscribed).toBe(true)
    expect(subscriptions.of('books')).toEqual({ subscribed: false, canSubscribe: true })
    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('finishes a guest’s press on a blog no longer offered: reads its mark, and leaves one’s own alone', async () => {
    fetchMock.mockImplementation(async (url: string, options: { query?: { ids: string[] } }) =>
      url === '/bff/subscription'
        ? done(true)
        : marksOf([options.query!.ids[0]!, false, options.query!.ids[0] !== 'anna']),
    )
    const subscriptions = store()
    rememberPendingAction(sessionStorage, subscribeFromPostAction('anna'), '/new')
    await subscriptions.offer(['books'])
    expect(fetchMock.mock.calls.map(([url]) => url)).toEqual(['/bff/subscription-marks'])
    rememberPendingAction(sessionStorage, subscribeFromPostAction('boris'), '/new')
    await subscriptions.offer([])
    expect(subscriptions.of('boris')?.subscribed).toBe(true)
    expect(toasts).toEqual([])
  })

  it('has no button on one’s own blog and keeps an unread one unseen', async () => {
    fetchMock.mockResolvedValue(marksOf(['anna', false, false]))
    const subscriptions = store()
    const button = mount(SubscribeButton, { props: { blog: anna, subscriptions } })
    expect(button.classes()).toContain('subscribe--unknown')
    await subscriptions.load(['anna'])
    expect(button.find('button').exists()).toBe(false)
  })

  it('reads each blog once per page and again what was not read', async () => {
    fetchMock.mockRejectedValueOnce(new Error('x')).mockResolvedValue(marksOf())
    const ids = ref(['a', 'a', 'b'])
    const subscriptions = store()
    mount(defineComponent({ setup: () => (useSubscriptionMarks(() => ids.value), () => h('div')) }), {
      global: { provide: { [blogSubscriptionsKey as symbol]: subscriptions } },
    })
    const asked = () => fetchMock.mock.calls.map(([, options]) => options.query.ids)
    await flushPromises()
    ids.value = ['a', 'b', 'c']
    await flushPromises()
    ids.value = ['a', 'b', 'c', 'd']
    await flushPromises()
    expect(asked()).toEqual([['a', 'b'], ['a', 'b', 'c'], ['d']])
  })

  it('is on the cards of a feed, except those of the blog whose page it is', async () => {
    fetchMock.mockResolvedValue(marksOf(['books', true, true]))
    const feed = mount(FeedView, {
      props: {
        state: { status: 'found', posts: [item('p1', anna), item('p2', anna, books)], hasMore: false },
        pageBlogId: 'anna',
      },
      global: {
        provide: { [blogSubscriptionsKey as symbol]: store() },
        stubs: { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } },
      },
    })
    await flushPromises()
    await nextTick()
    expect(fetchMock.mock.calls.map(([, options]) => options.query.ids)).toEqual([['books']])
    const cards = feed.findAll('[data-testid="feed-card"]')
    expect(cards[0]!.find('[data-testid="feed-card-subscribe"]').exists()).toBe(false)
    expect(cards[1]!.get('[data-testid="feed-card-subscribe"]').text()).toBe('Вы подписаны')
  })
})
