import { describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import {
  appendPage,
  feedEntryKey,
  feedPostPath,
  feedSnapshotLimit,
  loadBlogFeed,
  loadFreshFeed,
  loadMyFeed,
  loadPopularFeed,
  loadTopFeed,
  isTopPeriod,
  topPeriodPath,
  topPeriods,
  rememberFeed,
  feedCommentPath,
  feedItemPath,
  feedPreview,
  type FeedPost,
  type FeedSnapshot,
} from '../../api/feeds'

// Reading the fresh feed page by page (E08-01, ADR-0043).
function clientAnswering(status: number, body: unknown) {
  const fetch = vi.fn(
    async () =>
      new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } }),
  )
  return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
}

const post = (id: string) =>
  ({ post: { id, blogId: 'b1', slug: null }, author: null, topic: null }) as unknown as FeedPost

describe('loadFreshFeed', () => {
  it('reads the first page without a cursor', async () => {
    const page = { items: [post('p1')], nextCursor: 'next' }
    const { client, fetch } = clientAnswering(200, page)
    expect(await loadFreshFeed(client)).toEqual({ status: 'found', page })
    expect((fetch.mock.calls[0] as unknown as [Request])[0].url).toBe('http://api.test/api/v1/feeds/fresh')
  })

  it('passes the cursor of the previous page back as it is', async () => {
    const { client, fetch } = clientAnswering(200, { items: [], nextCursor: null })
    await loadFreshFeed(client, 'eyJhIjoxfQ')
    expect((fetch.mock.calls[0] as unknown as [Request])[0].url).toBe(
      'http://api.test/api/v1/feeds/fresh?cursor=eyJhIjoxfQ',
    )
  })

  it('asks the server for the threshold of the rating filter, with the cursor or without', async () => {
    const { client, fetch } = clientAnswering(200, { items: [], nextCursor: null })
    await loadFreshFeed(client, null, 5)
    await loadFreshFeed(client, 'Mg', -10)
    await loadFreshFeed(client, null, null)
    const urls = (fetch.mock.calls as unknown as [Request][]).map(([request]) => request.url)
    expect(urls).toEqual([
      'http://api.test/api/v1/feeds/fresh?minRating=5',
      'http://api.test/api/v1/feeds/fresh?cursor=Mg&minRating=-10',
      'http://api.test/api/v1/feeds/fresh',
    ])
  })

  it('is an error when the API fails or cannot be reached', async () => {
    expect(await loadFreshFeed(clientAnswering(400, { code: 'invalid_cursor' }).client, 'x')).toEqual({
      status: 'error',
    })
    const unreachable = createApiClient({
      baseUrl: 'http://api.test',
      fetch: vi.fn(async () => {
        throw new TypeError('network')
      }),
    })
    expect(await loadFreshFeed(unreachable)).toEqual({ status: 'error' })
  })
})

describe('loadBlogFeed', () => {
  it('reads a page of one blog or topic with the cursor of the previous page (E11-01)', async () => {
    const page = { items: [post('p1')], nextCursor: null }
    const { client, fetch } = clientAnswering(200, page)
    expect(await loadBlogFeed(client, 'b1', 'eyJhIjoxfQ')).toEqual({ status: 'found', page })
    expect((fetch.mock.calls[0] as unknown as [Request])[0].url).toBe(
      'http://api.test/api/v1/feeds/blogs/b1?cursor=eyJhIjoxfQ',
    )
  })

  it('is an error when the blog is gone or the API fails', async () => {
    const gone = clientAnswering(404, { code: 'posts.blog_not_found' }).client
    expect(await loadBlogFeed(gone, 'b1')).toEqual({ status: 'error' })
    expect(await loadBlogFeed(clientAnswering(500, {}).client, 'b1')).toEqual({ status: 'error' })
  })
})

describe('loadPopularFeed', () => {
  it('reads a page by hotness, passing the cursor back as it is (E08-05a)', async () => {
    const page = { items: [post('p1')], nextCursor: null }
    const { client, fetch } = clientAnswering(200, page)
    expect(await loadPopularFeed(client)).toEqual({ status: 'found', page })
    await loadPopularFeed(client, 'eyJhIjoxfQ')
    const urls = fetch.mock.calls.map((call) => (call as unknown as [Request])[0].url)
    expect(urls).toEqual([
      'http://api.test/api/v1/feeds/popular',
      'http://api.test/api/v1/feeds/popular?cursor=eyJhIjoxfQ',
    ])
  })

  it('is a failure when the API refuses or does not answer', async () => {
    expect(await loadPopularFeed(clientAnswering(500, {}).client)).toEqual({ status: 'error' })
    const fetch = vi.fn(async () => {
      throw new TypeError('offline')
    })
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await loadPopularFeed(client)).toEqual({ status: 'error' })
  })
})

describe('loadTopFeed', () => {
  it('reads the top of a period, passing the cursor back as it is', async () => {
    const page = { items: [post('p1')], nextCursor: null }
    const { client, fetch } = clientAnswering(200, page)
    expect(await loadTopFeed(client, 'week')).toEqual({ status: 'found', page })
    await loadTopFeed(client, 'all', 'eyJhIjoxfQ')
    const urls = fetch.mock.calls.map((call) => (call as unknown as [Request])[0].url)
    expect(urls).toEqual([
      'http://api.test/api/v1/feeds/top/week',
      'http://api.test/api/v1/feeds/top/all?cursor=eyJhIjoxfQ',
    ])
  })

  it('is a failure when the API refuses or does not answer', async () => {
    expect(await loadTopFeed(clientAnswering(500, {}).client, 'day')).toEqual({ status: 'error' })
    const fetch = vi.fn(async () => {
      throw new TypeError('offline')
    })
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await loadTopFeed(client, 'day')).toEqual({ status: 'error' })
  })
})

describe('top periods', () => {
  it('are the day, week, month, year and all time, each at its own address', () => {
    expect([...topPeriods]).toEqual(['day', 'week', 'month', 'year', 'all'])
    expect(topPeriods.map(topPeriodPath)).toEqual([
      '/top/day',
      '/top/week',
      '/top/month',
      '/top/year',
      '/top/all',
    ])
  })

  it('know only their own names', () => {
    expect(isTopPeriod('year')).toBe(true)
    expect(isTopPeriod('Year')).toBe(false)
    expect(isTopPeriod('century')).toBe(false)
    expect(isTopPeriod(undefined)).toBe(false)
  })
})

describe('loadMyFeed', () => {
  it('reads a page of the subscriptions of the reader with the cursor of the previous page (E08-04)', async () => {
    const page = { items: [post('p1')], nextCursor: 'next' }
    const { client, fetch } = clientAnswering(200, page)
    expect(await loadMyFeed(client, 'eyJhIjoxfQ')).toEqual({ status: 'found', page })
    expect((fetch.mock.calls[0] as unknown as [Request])[0].url).toBe(
      'http://api.test/api/v1/feeds/my?cursor=eyJhIjoxfQ',
    )
  })

  it('asks for the order by hotness with every page (E08-04a)', async () => {
    const { client, fetch } = clientAnswering(200, { items: [], nextCursor: null })
    await loadMyFeed(client, 'abc', 'popular')
    expect((fetch.mock.calls[0] as unknown as [Request])[0].url).toBe(
      'http://api.test/api/v1/feeds/my?cursor=abc&sort=popular',
    )
  })

  it('is an error when the person is signed out or the API fails', async () => {
    expect(await loadMyFeed(clientAnswering(401, {}).client)).toEqual({ status: 'error' })
    expect(await loadMyFeed(clientAnswering(500, {}).client)).toEqual({ status: 'error' })
  })
})

describe('appendPage', () => {
  it('adds the next page after the posts shown and never shows a post twice', () => {
    const shown = [post('p1'), post('p2')]
    expect(
      appendPage(shown, { items: [post('p2'), post('p3')], nextCursor: null }).map((p) => p.post.id),
    ).toEqual(['p1', 'p2', 'p3'])
  })
})

describe('feedPostPath', () => {
  it('leads through the blog id to the post, which redirects to its canonical address', () => {
    expect(feedPostPath({ id: 'p1', slug: 'privet', blogId: 'b1' })).toBe('/u/b1/p1-privet')
    expect(feedPostPath({ id: 'p1', slug: null, blogId: 'b1' })).toBe('/u/b1/p1')
  })
})

describe('feedItemPath', () => {
  const author = {
    id: 'b1',
    type: 'personal',
    name: null,
    nickname: 'anna',
    avatarSources: [],
    verified: false,
  }
  const topic = {
    id: 't1',
    type: 'topic',
    name: 'Книги',
    nickname: 'books',
    avatarSources: [],
    verified: false,
  }
  const post = { id: 'p1', slug: 'privet', blogId: 'b1' } as unknown as FeedPost['post']

  it('leads to the post in its topic, else in the author blog it is in, else by the blog id', () => {
    expect(feedItemPath({ post: { ...post, blogId: 't1' }, author, topic })).toBe('/books/p1-privet')
    expect(feedItemPath({ post, author, topic: null })).toBe('/u/anna/p1-privet')
    expect(feedItemPath({ post: { ...post, blogId: 'b9' }, author, topic: null })).toBe('/u/b9/p1-privet')
    expect(feedItemPath({ post, author: null, topic: null })).toBe('/u/b1/p1-privet')
  })

  it('leads to a comment on the post page by its fragment (E08-15)', () => {
    expect(feedCommentPath({ post, author, topic: null }, 'c1')).toBe('/u/anna/p1-privet#comment-c1')
  })
})

// The cut of a longread on its card (E08-02, ADR-0052).
describe('feedPreview', () => {
  const paragraph = (text: string) => ({ type: 'paragraph', data: { text } })
  const document = (blocks: unknown[]) => ({ version: 1, blocks })

  it('gives a post of up to three short blocks whole', () => {
    const short = document([paragraph('Раз'), paragraph('Два'), paragraph('Три')])
    expect(feedPreview(short)).toEqual({ document: short, cut: false })
  })

  it('cuts a post after its third block', () => {
    const long = document([paragraph('1'), paragraph('2'), paragraph('3'), paragraph('4')])
    expect(feedPreview(long)).toEqual({ document: document(long.blocks.slice(0, 3)), cut: true })
  })

  it('cuts after the block whose text reaches 600 characters, but shows the first block always', () => {
    const big = 'а'.repeat(400)
    const long = document([paragraph(big), paragraph(big), paragraph('хвост')])
    expect(feedPreview(long).document).toEqual(document(long.blocks.slice(0, 2)))
    const huge = document([paragraph('б'.repeat(2000)), paragraph('хвост')])
    expect(feedPreview(huge)).toEqual({ document: document(huge.blocks.slice(0, 1)), cut: true })
  })

  it('counts the text people read, not the markup, file ids or addresses', () => {
    const marked = `<b>${'в'.repeat(250)}</b>`
    const image = {
      type: 'image',
      data: { file: { id: 'x'.repeat(900), url: 'y'.repeat(900) }, caption: '' },
    }
    const blocks = [paragraph(marked), image, paragraph(marked)]
    expect(feedPreview(document(blocks)).cut).toBe(false)
  })

  it('gives anything that is not a document as it is', () => {
    expect(feedPreview(null)).toEqual({ document: null, cut: false })
  })
})

// Coming back to a feed (E08-03, ADR-0051): a snapshot per history entry.
describe('rememberFeed', () => {
  const snapshot = (id: string): FeedSnapshot => ({ posts: [post(id)], cursor: null })

  it('keeps the newest snapshot of an entry', () => {
    const store = rememberFeed(rememberFeed({}, 'fresh:a', snapshot('p1')), 'fresh:a', snapshot('p2'))
    expect(store).toEqual({ 'fresh:a': snapshot('p2') })
  })

  it('forgets the entry seen longest ago beyond the limit', () => {
    let store: Record<string, FeedSnapshot> = {}
    for (let n = 0; n <= feedSnapshotLimit; n++) store = rememberFeed(store, `fresh:${n}`, snapshot(`p${n}`))
    expect(Object.keys(store)).toHaveLength(feedSnapshotLimit)
    expect(store['fresh:0']).toBeUndefined()
    expect(store[`fresh:${feedSnapshotLimit}`]).toEqual(snapshot(`p${feedSnapshotLimit}`))
  })
})

describe('feedEntryKey', () => {
  function fakeHistory(state: unknown) {
    const history = { state, replaceState: vi.fn((next: unknown) => (history.state = next)) }
    return history
  }

  it('names a new entry once and keeps the router fields', () => {
    const history = fakeHistory({ back: '/', current: '/new', position: 3 })
    expect(feedEntryKey(history, () => 'k1')).toBe('k1')
    expect(history.state).toEqual({ back: '/', current: '/new', position: 3, feedEntry: 'k1' })
    expect(feedEntryKey(history, () => 'k2')).toBe('k1')
    expect(history.replaceState).toHaveBeenCalledTimes(1)
  })

  it('names an entry without a state', () => {
    const history = fakeHistory(null)
    expect(feedEntryKey(history, () => 'k1')).toBe('k1')
    expect(history.state).toEqual({ feedEntry: 'k1' })
  })

  it('makes different keys for different entries by default', () => {
    expect(feedEntryKey(fakeHistory({}))).not.toBe(feedEntryKey(fakeHistory({})))
  })
})
