import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick, ref, shallowRef } from 'vue'
import { useFeed } from '../../composables/useFeed'
import type { FeedLookup, FeedPost } from '../../api/feeds'

// The next page of a feed that answers late (#639): after the reader left, or after the feed became another one. Nuxt's
// `useAsyncData` is a fake whose first page the test sets; every later page waits until the test answers it.
const post = (id: string) =>
  ({ post: { id, blogId: 'b1', slug: null, publishedAt: null } }) as unknown as FeedPost
const found = (ids: string[], nextCursor: string | null = null): FeedLookup => ({
  status: 'found',
  page: { items: ids.map(post), nextCursor },
})

const first = shallowRef<FeedLookup | undefined>()
let answers: ((lookup: FeedLookup) => void)[] = []
const load = vi.fn((_cursor?: string | null) => new Promise<FeedLookup>((resolve) => answers.push(resolve)))

async function openFeed() {
  const feed = await useFeed('fresh', load)
  return { ...feed, ids: () => feed.posts.value?.map((item) => item.post.id) ?? null }
}

beforeEach(() => {
  answers = []
  load.mockClear()
  first.value = found(['p1', 'p2'], 'after-p2')
  vi.stubGlobal('useState', (_key: string, init: () => unknown) => ref(init()))
  vi.stubGlobal('useAsyncData', async () => ({ data: first, status: ref('success'), refresh: vi.fn() }))
})

afterEach(() => vi.unstubAllGlobals())

describe('useFeed', () => {
  it('adds the next page after the posts shown', async () => {
    const feed = await openFeed()
    const more = feed.loadMore()
    expect(feed.loadingMore.value).toBe(true)
    answers[0]!(found(['p3'], 'after-p3'))
    await more

    expect(load).toHaveBeenCalledWith('after-p2')
    expect(feed.ids()).toEqual(['p1', 'p2', 'p3'])
    expect(feed.cursor.value).toBe('after-p3')
    expect(feed.loadingMore.value).toBe(false)
  })

  it.each([
    ['page', found(['p3'], 'after-p3')],
    ['failure', { status: 'error' } as FeedLookup],
  ])('drops a %s that comes after the reader left the feed', async (_name, late) => {
    const feed = await openFeed()
    const more = feed.loadMore()
    // Nuxt clears the data of a page that is left.
    first.value = undefined
    await nextTick()
    answers[0]!(late)

    await expect(more).resolves.toBeUndefined()
    expect(feed.ids()).toBeNull()
    expect(feed.cursor.value).toBeNull()
    expect(feed.moreFailed.value).toBe(false)
    expect(feed.loadingMore.value).toBe(false)
  })

  it('drops the next page of a feed that was read again, and loads the next page of the new one', async () => {
    const feed = await openFeed()
    const stale = feed.loadMore()
    // Another rating threshold: the same last post, so the same cursor, but another feed.
    first.value = found(['p2'], 'after-p2')
    await nextTick()
    const more = feed.loadMore()
    expect(load).toHaveBeenCalledTimes(2)

    answers[0]!(found(['p3'], 'after-p3'))
    await stale
    expect(feed.ids()).toEqual(['p2'])
    expect(feed.loadingMore.value).toBe(true)

    answers[1]!(found(['p4']))
    await more
    expect(feed.ids()).toEqual(['p2', 'p4'])
    expect(feed.cursor.value).toBeNull()
    expect(feed.loadingMore.value).toBe(false)
  })

  it('drops the next page when «Показать новые» replaced the posts and the cursor', async () => {
    const feed = await openFeed()
    const more = feed.loadMore()
    feed.posts.value = [post('p9'), post('p8')]
    feed.cursor.value = 'after-p8'
    answers[0]!(found(['p3'], 'after-p3'))
    await more

    expect(feed.ids()).toEqual(['p9', 'p8'])
    expect(feed.cursor.value).toBe('after-p8')
    expect(feed.loadingMore.value).toBe(false)
  })

  it('keeps the next page when «Показать новые» only put posts on top', async () => {
    const feed = await openFeed()
    const more = feed.loadMore()
    feed.posts.value = [post('p9'), ...feed.posts.value!]
    answers[0]!(found(['p3']))
    await more

    expect(feed.ids()).toEqual(['p9', 'p1', 'p2', 'p3'])
  })

  // That «назад» brings back the posts of the order in use is in e2e/my-feed.spec.ts: it needs the browser's history.
  describe('with several orders (E08-04a)', () => {
    const order = ref('date')
    const openOrdered = async () => {
      const feed = await useFeed('my', load, () => order.value)
      return { ...feed, ids: () => feed.posts.value?.map((item) => item.post.id) ?? null }
    }

    beforeEach(() => {
      order.value = 'date'
    })

    it('drops the next page of the order left, before the first page of the new one comes', async () => {
      const feed = await openOrdered()
      const more = feed.loadMore()
      order.value = 'popular'
      answers[0]!(found(['p3'], 'after-p3'))
      await more
      expect(feed.ids()).toEqual(['p1', 'p2'])

      first.value = found(['p2', 'p1'], 'hot-p1')
      await nextTick()
      expect(feed.ids()).toEqual(['p2', 'p1'])
      expect(feed.loadingMore.value).toBe(false)
    })
  })
})
