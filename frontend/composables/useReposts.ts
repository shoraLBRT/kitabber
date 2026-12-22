// The reposts of a post on its page (E10-08, ADR-0117): the list is read in the browser through
// server/routes/bff/reposts.get.ts, so it carries the reader's token and leaves out the people they blocked; reposting
// goes through server/routes/bff/repost.post.ts. After a repost the list is read again, so the reader sees their own
// repost at its top; the list already shown stays in place meanwhile, and also when that read fails (#739).
// «Показать ещё» reads the next page with the cursor of the one before. The first page is read only
// when the section asks for it (`start`), once it comes near the screen.
import { computed, ref } from 'vue'
import { appendReposts, type Repost, type RepostOutcome, type RepostPage } from '../api/reposts'
import { t } from '../i18n'

/** What the list shows: a skeleton, the error with «Повторить», «Репостов пока нет», or the reposts. */
export type RepostsState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'empty' }
  | { status: 'found'; reposts: Repost[]; hasMore: boolean }

export function useReposts(postId: () => string) {
  const shown = ref<Repost[] | null>(null)
  const cursor = ref<string | null>(null)
  const loadingMore = ref(false)
  const moreFailed = ref(false)
  const sending = ref(false)
  const sendError = ref<string | null>(null)
  const reposted = ref(false)

  const read = (after?: string | null) =>
    $fetch<RepostPage>('/bff/reposts', { query: { postId: postId(), ...(after ? { cursor: after } : {}) } })

  const status = ref<'pending' | 'success' | 'error'>('pending')

  const refreshing = computed(() => status.value === 'pending' && shown.value !== null)
  /** The shown list could not be read again, so it may lack the reader's repost; until a read succeeds. */
  const refreshFailed = ref(false)
  /** Counts the reads of the first page: only the last one asked for may answer. */
  let refreshes = 0
  /** Counts the lists put in place of another: a next page asked for before is not a part of the new one. */
  let lists = 0

  async function refresh() {
    const own = ++refreshes
    status.value = 'pending'
    try {
      const page = await read()
      if (own !== refreshes) return
      takeFirstPage(page)
      refreshFailed.value = false
      status.value = 'success'
    } catch {
      if (own !== refreshes) return
      refreshFailed.value = shown.value !== null
      status.value = 'error'
    }
  }

  /** Puts a first page in the list: over the top of the shown one when they meet, instead of it otherwise. */
  function takeFirstPage(page: RepostPage) {
    const known = shown.value ?? []
    const last = page.nextCursor ? page.items.at(-1) : undefined
    const met = last ? known.findIndex((repost) => repost.id === last.id) : -1
    if (met !== -1) {
      // The reposts below, the cursor after them and a next page on its way all stay right.
      shown.value = appendReposts(page.items, known.slice(met + 1))
      return
    }
    lists++
    shown.value = page.items
    cursor.value = page.nextCursor ?? null
    loadingMore.value = false
    moreFailed.value = false
  }

  // Read in the browser only, when the list comes near the screen: it is under the comments, so a long tree is drawn
  // and used first without the list competing with it.
  let started = false
  /** Reads the first page once; the section calls it when it comes near the screen. */
  function start() {
    if (started) return
    started = true
    void refresh()
  }

  const state = computed<RepostsState>(() => {
    if (!shown.value) return { status: status.value === 'error' ? 'error' : 'loading' }
    if (shown.value.length === 0) return { status: 'empty' }
    return { status: 'found', reposts: shown.value, hasMore: cursor.value !== null }
  })

  async function loadMore() {
    if (!cursor.value || !shown.value || loadingMore.value) return
    const own = lists
    loadingMore.value = true
    moreFailed.value = false
    try {
      const page = await read(cursor.value)
      if (own !== lists) return
      shown.value = appendReposts(shown.value, page.items)
      cursor.value = page.nextCursor ?? null
    } catch {
      if (own === lists) moreFailed.value = true
    } finally {
      if (own === lists) loadingMore.value = false
    }
  }

  /** Reposts the post with `text`; `true` once the repost is there. */
  async function repost(text: string): Promise<boolean> {
    if (sending.value) return false
    sending.value = true
    sendError.value = null
    try {
      const outcome = await $fetch<RepostOutcome>('/bff/repost', {
        method: 'POST',
        body: { postId: postId(), text },
      }).catch((): RepostOutcome => ({ status: 'error' }))
      if (outcome.status === 'done') {
        reposted.value = true
        await refresh()
        return true
      }
      sendError.value =
        outcome.status === 'refused'
          ? outcome.message
          : outcome.status === 'unauthorized'
            ? t('reposts.signIn')
            : t('reposts.failed')
      return false
    } finally {
      sending.value = false
    }
  }

  return {
    state,
    refreshing,
    refreshFailed,
    loadingMore,
    moreFailed,
    loadMore,
    start,
    retry: () => refresh(),
    sending,
    sendError,
    reposted,
    repost,
  }
}
