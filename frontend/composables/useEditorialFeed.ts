// The widget «Материалы редакции» above «Популярное» and «Свежее» (E08-11, ADR-0196): asked in the browser after the
// page shows (server/routes/bff/editorial.get.ts), so a page render never waits on it, and asked again when the person
// signs in or out, since what they hid is left out. The widget is an addition to the feed, not a part of it: it is shown
// only when there are materials, and while loading, on an error or with none there is nothing in its place.
import { computed, watch } from 'vue'
import type { EditorialFeed } from '../api/editorial'
import type { FeedPost } from '../api/feeds'

export const editorialFeedKey = 'editorial-feed'

export type EditorialState = 'loading' | 'error' | 'empty' | 'ready'

/** The state of the widget from the read's status and what it gave. */
export function editorialState(
  status: 'idle' | 'pending' | 'success' | 'error',
  found: EditorialFeed | null,
): EditorialState {
  if (status === 'error') return 'error'
  if (status !== 'success' || !found) return 'loading'
  return found.posts.length > 0 ? 'ready' : 'empty'
}

export function useEditorialFeed() {
  const account = useAccount()
  const { data, status, refresh } = useAsyncData(
    editorialFeedKey,
    () => $fetch<EditorialFeed>('/bff/editorial'),
    { server: false, lazy: true, default: () => null },
  )
  watch(
    () => account.value.signedIn,
    () => refresh(),
  )
  const state = computed(() => editorialState(status.value, data.value))
  const posts = computed<FeedPost[]>(() => data.value?.posts ?? [])
  return { state, posts, refresh }
}
