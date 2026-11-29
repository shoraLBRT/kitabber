// The replies to a post on its page (E07-10, ADR-0163): the list is read in the browser through
// server/routes/bff/replies.get.ts, so it carries the reader's token and leaves out the people they blocked.
// «Показать ещё» reads the next page with the cursor of the one before. The first page is read only when the section
// asks for it (`start`), once it comes near the screen.
import { computed, ref } from 'vue'
import { appendReplies, type RepliesPage, type ReplyCard } from '../api/replies'

/** What the list shows: a skeleton, the error with «Повторить», «Ответов пока нет», or the replies. */
export type RepliesState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'empty' }
  | { status: 'found'; replies: ReplyCard[]; total: number; hasMore: boolean }

export function useReplies(postId: () => string) {
  const shown = ref<ReplyCard[] | null>(null)
  const total = ref(0)
  const cursor = ref<string | null>(null)
  const loadingMore = ref(false)
  const moreFailed = ref(false)
  const status = ref<'pending' | 'success' | 'error'>('pending')

  const read = (after?: string | null) =>
    $fetch<RepliesPage>('/bff/replies', { query: { postId: postId(), ...(after ? { cursor: after } : {}) } })

  async function refresh() {
    status.value = 'pending'
    try {
      const page = await read()
      shown.value = page.items
      total.value = page.total
      cursor.value = page.nextCursor ?? null
      moreFailed.value = false
      status.value = 'success'
    } catch {
      status.value = 'error'
    }
  }

  let started = false
  /** Reads the first page once; the section calls it when it comes near the screen. */
  function start() {
    if (started) return
    started = true
    void refresh()
  }

  const state = computed<RepliesState>(() => {
    if (status.value === 'error') return { status: 'error' }
    if (status.value !== 'success' || !shown.value) return { status: 'loading' }
    if (shown.value.length === 0) return { status: 'empty' }
    return { status: 'found', replies: shown.value, total: total.value, hasMore: cursor.value !== null }
  })

  async function loadMore() {
    if (!cursor.value || !shown.value || loadingMore.value) return
    loadingMore.value = true
    moreFailed.value = false
    try {
      const page = await read(cursor.value)
      shown.value = appendReplies(shown.value, page.items)
      total.value = page.total
      cursor.value = page.nextCursor ?? null
    } catch {
      moreFailed.value = true
    } finally {
      loadingMore.value = false
    }
  }

  return { state, loadingMore, moreFailed, loadMore, start, retry: () => refresh() }
}
