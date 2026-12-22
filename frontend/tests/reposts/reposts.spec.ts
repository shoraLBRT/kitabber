import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import FeedCard from '../../components/feed/FeedCard.vue'
import PostReposts from '../../components/post/PostReposts.vue'
import { createApiClient } from '../../api/client'
import type { FeedBlog, FeedPost } from '../../api/feeds'
import { actionText } from '../../api/notifications'
import type { Post } from '../../api/posts'
import {
  appendReposts,
  createRepost,
  isRepost,
  loadReposts,
  repostTextMaxLength,
  type Repost,
} from '../../api/reposts'
import { useReposts, type RepostsState } from '../../composables/useReposts'

// Reposts (E10-08, FR-REACT, ADR-0117): the outcomes of reposting and of reading the list, the list's states and the
// form on the post page, a repost's card in a feed with the original inside, and the notification's text. Both
// profiles against the fake API: e2e/reposts.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const postId = '0195f3a0-0000-7000-8000-0000000000c1'

const anna: FeedBlog = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}
const boris: FeedBlog = {
  id: '0195f3a0-0000-7000-8000-0000000000b2',
  type: 'personal',
  name: 'Борис',
  nickname: 'boris',
  avatarSources: [],
  verified: false,
}

function clientAnswering(status: number, body: unknown) {
  const fetch = vi.fn(
    async () =>
      new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } }),
  )
  return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
}

function post(extra: Partial<Post> = {}): Post {
  return {
    id: postId,
    blogId: anna.id,
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
    title: 'Привет, мир',
    slug: 'privet-mir',
    body: { version: 1, blocks: [{ id: 'b1', type: 'paragraph', data: { text: 'Первый абзац.' } }] } as never,
    status: 'published',
    origin: 'native',
    source: null,
    createdAt: '2026-11-20T10:00:00Z',
    updatedAt: '2026-11-20T10:00:00Z',
    publishedAt: '2026-11-20T10:00:00Z',
    images: {},
    imagePreviews: {},
    mentions: {},
    viewCount: 7,
    revision: 1,
    comments: 'everyone',
    readingMinutes: 0,
    underReview: false,
    premoderated: false,
    editorial: false,
    homePinned: false,
    noIndex: false,
    ...extra,
  }
}

const repost = (id: string, text: string | null): Repost => ({
  id,
  authorAccountId: '0195f3a0-0000-7000-8000-000000000002',
  author: boris,
  text,
  publishedAt: '2026-11-21T10:00:00Z',
})

describe('createRepost', () => {
  it('gives the new repost and sends a blank text as none', async () => {
    const { client, fetch } = clientAnswering(201, post({ id: 'r1', repostOfPostId: postId }))

    expect(await createRepost(client, postId, '   ')).toEqual({ status: 'done', id: 'r1' })
    const request = (fetch.mock.calls[0] as unknown as [Request])[0]
    expect(new URL(request.url).pathname).toBe(`/api/v1/posts/${postId}/reposts`)
    expect(await request.json()).toEqual({ text: null })
  })

  it.each([
    [409, 'posts.already_reposted', 'Вы уже сделали репост этого поста.'],
    [403, 'posts.repost_own_post', 'Свой пост нельзя репостнуть.'],
    [403, 'account.email_not_confirmed', 'Чтобы делать репосты, подтвердите почту.'],
    [404, 'posts.post_not_found', 'Этого поста больше нет.'],
    [400, 'validation_failed', 'Текст к репосту — не длиннее 1000 символов.'],
  ])('tells why the server refused with %i %s', async (status, code, message) => {
    const { client } = clientAnswering(status, { status, code })
    expect(await createRepost(client, postId, 'Текст')).toEqual({ status: 'refused', message })
  })

  it('tells a signed-out person apart from a failure', async () => {
    expect(await createRepost(clientAnswering(401, {}).client, postId, '')).toEqual({
      status: 'unauthorized',
    })
    expect(await createRepost(clientAnswering(500, {}).client, postId, '')).toEqual({ status: 'error' })
  })
})

describe('loadReposts', () => {
  it('reads a page after the cursor and fails as an error', async () => {
    const page = { items: [repost('r1', 'Текст')], nextCursor: null }
    const { client, fetch } = clientAnswering(200, page)

    expect(await loadReposts(client, postId, 'abc')).toEqual({ status: 'found', page })
    const url = new URL((fetch.mock.calls[0] as unknown as [Request])[0].url)
    expect(url.searchParams.get('cursor')).toBe('abc')
    expect(await loadReposts(clientAnswering(404, {}).client, postId)).toEqual({ status: 'error' })
  })

  it('appends the next page, each repost once', () => {
    const first = repost('r1', null)
    expect(appendReposts([first], [first, repost('r2', null)]).map((r) => r.id)).toEqual(['r1', 'r2'])
  })
})

describe('PostReposts', () => {
  const mountList = (state: RepostsState, props: Record<string, unknown> = {}) =>
    mount(PostReposts, { props: { state, ...props }, global: { stubs } })

  it('shows a skeleton while loading, «Повторить» on a failure and a quiet text when empty', async () => {
    // The skeleton holds the place of the empty text (#735), which only its size shows.
    const loading = mountList({ status: 'loading' }).get('[data-testid="reposts-loading"]')
    expect(loading.attributes('aria-busy')).toBe('true')
    expect(loading.find('[role="status"]').exists()).toBe(true)
    expect(loading.get('[aria-hidden="true"]').text()).toBe('Репостов пока нет.')
    const failed = mountList({ status: 'error' })
    expect(failed.get('[data-testid="reposts-error"]').text()).toContain('Не удалось загрузить репосты.')
    await failed.get('[data-testid="reposts-error"] button').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
    expect(mountList({ status: 'empty' }).get('[data-testid="reposts-empty"]').text()).toBe(
      'Репостов пока нет.',
    )
  })

  it('says over the kept list that it could not be read again and offers «Повторить»', async () => {
    const wrapper = mountList(
      { status: 'found', reposts: [repost('r1', null)], hasMore: false },
      { reposted: true, refreshFailed: true },
    )
    expect(wrapper.findAll('[data-testid="repost-item"]')).toHaveLength(1)
    const failed = wrapper.get('[data-testid="reposts-refresh-failed"]')
    expect(failed.get('[role="alert"]').text()).toBe('Не удалось обновить список репостов.')
    await failed.get('button').trigger('click')
    expect(wrapper.emitted('retry')).toHaveLength(1)
  })

  it('lists who reposted with their text and offers the next page', async () => {
    const wrapper = mountList({
      status: 'found',
      reposts: [repost('r1', 'Почитайте'), repost('r2', null)],
      hasMore: true,
    })
    const items = wrapper.findAll('[data-testid="repost-item"]')
    expect(items).toHaveLength(2)
    expect(items[0]!.text()).toContain('Борис')
    expect(items[0]!.get('a').attributes('href')).toBe('/u/boris')
    expect(items[0]!.get('[data-testid="repost-item-text"]').text()).toBe('Почитайте')
    expect(items[1]!.find('[data-testid="repost-item-text"]').exists()).toBe(false)
    await wrapper.get('[data-testid="reposts-more"]').trigger('click')
    expect(wrapper.emitted('more')).toHaveLength(1)
  })

  it('offers «Сделать репост» only to who may repost, and sends the text from the form', async () => {
    expect(mountList({ status: 'empty' }).find('[data-testid="repost-open"]').exists()).toBe(false)
    const wrapper = mountList({ status: 'empty' }, { canRepost: true })
    await wrapper.get('[data-testid="repost-open"]').trigger('click')
    const text = wrapper.get('[data-testid="repost-text"]')
    expect(text.attributes('maxlength')).toBe(String(repostTextMaxLength))
    await text.setValue('Обязательно к прочтению')
    await wrapper.get('[data-testid="repost-form"]').trigger('submit')
    expect(wrapper.emitted('repost')).toEqual([['Обязательно к прочтению']])
  })

  it('shows the server’s reason and, once reposted, a confirmation instead of the button', async () => {
    const refused = mountList(
      { status: 'empty' },
      { canRepost: true, sendError: 'Вы уже сделали репост этого поста.' },
    )
    await refused.get('[data-testid="repost-open"]').trigger('click')
    expect(refused.get('[data-testid="repost-error"]').text()).toBe('Вы уже сделали репост этого поста.')

    const done = mountList({ status: 'empty' }, { canRepost: true, reposted: true })
    expect(done.get('[data-testid="repost-done"]').text()).toBe('Репост опубликован в вашем блоге.')
    expect(done.find('[data-testid="repost-open"]').exists()).toBe(false)
  })
})

describe('useReposts', () => {
  type Page = { items: Repost[]; nextCursor: string | null }
  type Read = { cursor?: string; answer: (page: Page) => Promise<unknown>; fail: () => Promise<unknown> }

  /** The list with every read held until the test answers it; a repost is accepted at once. */
  function heldList() {
    const reads: Read[] = []
    vi.stubGlobal('$fetch', (path: string, options: { query?: { cursor?: string } }) => {
      if (path === '/bff/repost') return Promise.resolve({ status: 'done', id: 'mine' })
      return new Promise<Page>((resolve, reject) =>
        reads.push({
          cursor: options.query?.cursor,
          answer: (page) => {
            resolve(page)
            return flushPromises()
          },
          fail: () => {
            reject(new Error('offline'))
            return flushPromises()
          },
        }),
      )
    })
    return { list: useReposts(() => postId), reads }
  }

  const page = (ids: string[], nextCursor: string | null = null): Page => ({
    items: ids.map((id) => repost(id, null)),
    nextCursor,
  })
  const ids = (state: RepostsState) =>
    state.status === 'found' ? state.reposts.map((item) => item.id) : state.status

  afterEach(() => vi.unstubAllGlobals())

  it('keeps the list in place while it is read again after a repost', async () => {
    const { list, reads } = heldList()
    list.start()
    expect(list.state.value.status).toBe('loading')
    await reads[0]!.answer(page(['a', 'b']))

    void list.repost('')
    await flushPromises()
    expect(reads).toHaveLength(2)
    expect(ids(list.state.value)).toEqual(['a', 'b'])
    await reads[1]!.answer(page(['mine', 'a', 'b']))
    expect(ids(list.state.value)).toEqual(['mine', 'a', 'b'])
  })

  it('keeps «Репостов пока нет» in place while it is read again after a repost', async () => {
    const { list, reads } = heldList()
    list.start()
    await reads[0]!.answer(page([]))

    void list.repost('')
    await flushPromises()
    expect(list.state.value.status).toBe('empty')
    await reads[1]!.answer(page(['mine']))
    expect(ids(list.state.value)).toEqual(['mine'])
  })

  it('keeps the list when it could not be read again, says so, and «Повторить» reads it', async () => {
    const { list, reads } = heldList()
    list.start()
    await reads[0]!.answer(page(['a']))

    const done = list.repost('')
    await flushPromises()
    await reads[1]!.fail()
    expect(await done).toBe(true)
    expect(list.reposted.value).toBe(true)
    expect(ids(list.state.value)).toEqual(['a'])
    expect(list.refreshFailed.value).toBe(true)

    void list.retry()
    expect(ids(list.state.value)).toEqual(['a'])
    expect(list.refreshing.value).toBe(true)
    await reads[2]!.answer(page(['mine', 'a']))
    expect(ids(list.state.value)).toEqual(['mine', 'a'])
    expect(list.refreshFailed.value).toBe(false)
  })

  it('shows the error and then the skeleton when the first load fails and is tried again', async () => {
    const { list, reads } = heldList()
    list.start()
    await reads[0]!.fail()
    expect(list.state.value.status).toBe('error')

    void list.retry()
    expect(list.state.value.status).toBe('loading')
    await reads[1]!.answer(page(['a']))
    expect(ids(list.state.value)).toEqual(['a'])
  })

  it('keeps the pages read below and takes a next page that answers after the list was read again', async () => {
    const { list, reads } = heldList()
    list.start()
    await reads[0]!.answer(page(['a', 'b'], 'after-b'))
    void list.loadMore()
    await reads[1]!.answer(page(['c', 'd'], 'after-d'))
    void list.loadMore()
    void list.repost('')
    await flushPromises()

    await reads[3]!.answer(page(['mine', 'a'], 'after-a'))
    expect(ids(list.state.value)).toEqual(['mine', 'a', 'b', 'c', 'd'])
    await reads[2]!.answer(page(['e']))
    expect(reads[2]!.cursor).toBe('after-d')
    expect(ids(list.state.value)).toEqual(['mine', 'a', 'b', 'c', 'd', 'e'])
    expect(list.state.value).toMatchObject({ hasMore: false })
  })

  it('drops a next page of a list that another one has replaced', async () => {
    const { list, reads } = heldList()
    list.start()
    await reads[0]!.answer(page(['a'], 'after-a'))
    void list.loadMore()
    void list.repost('')
    await flushPromises()

    await reads[2]!.answer(page(['mine', 'x'], 'after-x'))
    expect(list.loadingMore.value).toBe(false)
    await reads[1]!.answer(page(['b']))
    expect(ids(list.state.value)).toEqual(['mine', 'x'])
    expect(list.state.value).toMatchObject({ hasMore: true })
  })

  it('does not let a slow first load take the repost back out', async () => {
    const { list, reads } = heldList()
    list.start()
    void list.repost('')
    await flushPromises()
    await reads[1]!.answer(page(['mine', 'a']))
    await reads[0]!.answer(page(['a']))
    expect(ids(list.state.value)).toEqual(['mine', 'a'])
  })
})

describe('a repost in a feed', () => {
  const original = post()
  const card: FeedPost = {
    post: post({
      id: 'r1',
      blogId: boris.id,
      authorAccountId: '0195f3a0-0000-7000-8000-000000000002',
      title: null,
      slug: null,
      body: { version: 1, blocks: [] } as never,
      publishedAt: '2026-11-21T10:00:00Z',
      viewCount: 0,
      repostOfPostId: postId,
      repostText: 'Хороший пост',
    }),
    author: boris,
    topic: null,
    bestComment: null,
    original: { post: original, author: anna, topic: null },
    pinned: false,
  }

  it('is a repost only with its original', () => {
    expect(isRepost(card)).toBe(true)
    expect(isRepost({ ...card, original: null })).toBe(false)
    expect(isRepost({ ...card, post: original, original: null })).toBe(false)
  })

  it('shows the reposter and their text over the original, which the card leads to', () => {
    const wrapper = mount(FeedCard, { props: { item: card }, global: { stubs } })
    const header = wrapper.get('[data-testid="feed-card-repost"]')
    expect(header.text()).toContain('Борис')
    expect(header.text()).toContain('сделал репост')
    expect(header.get('a').attributes('href')).toBe('/u/boris')
    expect(wrapper.get('[data-testid="feed-card-repost-text"]').text()).toBe('Хороший пост')
    expect(wrapper.get('[data-testid="feed-card-author"]').text()).toContain('Анна')
    expect(wrapper.get('[data-testid="feed-card-title"]').attributes('href')).toBe(
      `/u/anna/${postId}-privet-mir`,
    )
    expect(wrapper.text()).toContain('Первый абзац.')
    expect(wrapper.get('[data-testid="feed-card-views"]').text()).toContain('7')
  })

  it('names a repost in the notifications', () => {
    expect(actionText({ type: 'repost' })).toBe('сделал репост вашего поста')
  })
})
