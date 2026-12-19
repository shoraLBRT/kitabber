// A feed read page by page (FR-FEED, ADR-0043) that comes back where it was (E08-03, ADR-0051). The first page is read
// on the server; later pages come from the browser with the cursor of the page before. What the feed shows is kept per
// history entry: «назад» from a post draws the same posts at once, without asking the API, so the router's saved
// scroll position lands on the same post. A new visit to the feed (a link, the menu) reads it again.
import { computed, ref, watch } from 'vue'
import {
  appendPage,
  feedEntryKey,
  rememberFeed,
  type FeedLookup,
  type FeedPost,
  type FeedSnapshot,
  type FeedState,
} from '../api/feeds'

/**
 * @param variant What the cursors of the feed belong to when one feed has several orders (E08-04a): each order keeps its
 * own snapshot, so «назад» never continues one order with the cursor of another. The page calls `retry` on a change.
 */
export async function useFeed(
  name: string,
  load: (cursor?: string | null) => Promise<FeedLookup>,
  variant?: () => string,
) {
  const snapshots = useState<Record<string, FeedSnapshot>>('feed:snapshots', () => ({}))
  const key = import.meta.client ? feedEntryKey(window.history) : null
  const entryNow = () => (key ? `${variant ? `${name}:${variant()}` : name}:${key}` : null)
  const opened = entryNow()
  const saved = opened ? snapshots.value[opened] : undefined

  const { data, status, refresh } = await useAsyncData(`feed:${name}`, () => load(), {
    lazy: true,
    immediate: !saved,
  })

  const posts = ref<FeedPost[] | null>(saved?.posts ?? null)
  const cursor = ref<string | null>(saved?.cursor ?? null)
  const loadingMore = ref(false)
  const moreFailed = ref(false)
  // A next page asked before the feed was read again or left is dropped when it answers (#639).
  let generation = 0

  // The posts start again whenever the first page is read again.
  watch(
    data,
    (first) => {
      posts.value = first?.status === 'found' ? first.page.items : null
      cursor.value = first?.status === 'found' ? first.page.nextCursor : null
      generation++
      loadingMore.value = false
      moreFailed.value = false
    },
    { immediate: !saved },
  )

  watch(
    [posts, cursor],
    ([shown, next]) => {
      const entry = entryNow()
      if (entry && shown)
        snapshots.value = rememberFeed(snapshots.value, entry, { posts: shown, cursor: next })
    },
    { immediate: true },
  )

  const state = computed<FeedState>(() => {
    if (status.value === 'pending') return { status: 'loading' }
    if (posts.value) return { status: 'found', posts: posts.value, hasMore: cursor.value !== null }
    if (data.value?.status === 'error') return { status: 'error' }
    return { status: 'loading' }
  })

  async function loadMore() {
    if (!cursor.value || !posts.value || loadingMore.value) return
    const asked = generation
    const after = cursor.value
    const order = variant?.()
    loadingMore.value = true
    const next = await load(after)
    // Dropped as well once another order is chosen: its first page is on the way.
    if (asked !== generation || order !== variant?.()) return
    loadingMore.value = false
    // «Показать новые» put another feed in place of this one: the page does not follow its posts.
    if (cursor.value !== after) return
    if (next.status === 'error') {
      moreFailed.value = true
      return
    }
    moreFailed.value = false
    posts.value = appendPage(posts.value, next.page)
    cursor.value = next.page.nextCursor
  }

  // `posts` and `cursor` are what the feed shows; «Показать новые» puts new posts on top of them (useNewPosts).
  return { state, posts, cursor, loadingMore, moreFailed, loadMore, retry: () => refresh() }
}
