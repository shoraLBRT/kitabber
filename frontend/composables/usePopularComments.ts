// The widget «Популярные комментарии» of the desktop's right column (E08-12, ADR-0105): asked in the browser after
// the page shows (server/routes/bff/popular-comments.get.ts), so a page render never waits on it, and only while the
// right column is on the screen (`shown`): a phone and a narrow window never ask. Asked again when the person signs
// in or out, since the authors they blocked are left out. The authors' names and avatars come with it (#724, ADR-0054).
import { computed, watch, type Ref } from 'vue'
import { authorsOf } from '../api/comments'
import type { PopularComments } from '../api/popular-comments'
import type { WidgetState } from '../components/shell/ShellWidget.vue'

export const popularCommentsKey = 'popular-comments'

/** The state of the widget from the read's status and what it gave. */
export function popularCommentsState(
  status: 'idle' | 'pending' | 'success' | 'error',
  found: PopularComments | null,
): WidgetState {
  if (status === 'error') return 'error'
  if (status !== 'success' || !found) return 'loading'
  return found.comments.length > 0 ? 'ready' : 'empty'
}

export function usePopularComments(shown: Ref<boolean>) {
  const account = useAccount()
  const { data, status, refresh } = useAsyncData(
    popularCommentsKey,
    async () => {
      if (!shown.value) return null
      return await $fetch<PopularComments>('/bff/popular-comments')
    },
    {
      server: false,
      lazy: true,
      default: () => null,
      watch: [shown],
      // Nuxt 4 takes a stored null for a hit while the page hydrates: the read before the column showed would stick (#694).
      getCachedData: () => undefined,
    },
  )
  watch(
    () => account.value.signedIn,
    () => refresh(),
  )
  const state = computed(() => popularCommentsState(status.value, data.value))
  const comments = computed(() => data.value?.comments ?? [])
  const authors = computed(() => authorsOf(comments.value, data.value?.authors))
  return { state, comments, authors, refresh }
}
