// The widget «Интересные блоги» of the desktop's right column (E14-07, ADR-0233), read as «Популярные комментарии» are
// (usePopularComments): in the browser after the page shows and only while the column is on the screen (`shown`), so a
// phone and a narrow window never ask; again when the person signs in or out. A blog subscribed to here stays in the list
// as «Вы подписаны» until the next read, so nothing moves under the pointer and the press can be taken back.
import { computed, inject, watch, type Ref } from 'vue'
import { loadInterestingBlogs, type InterestingBlog } from '../api/interesting-blogs'
import type { WidgetState } from '../components/shell/ShellWidget.vue'
import { blogSubscriptionsKey } from './useBlogSubscriptions'

export const interestingBlogsKey = 'interesting-blogs'

/** The state of the widget from the read's status and what it gave. */
export function interestingBlogsState(
  status: 'idle' | 'pending' | 'success' | 'error',
  found: readonly InterestingBlog[] | null,
): WidgetState {
  if (status === 'error') return 'error'
  if (status !== 'success' || !found) return 'loading'
  return found.length > 0 ? 'ready' : 'empty'
}

export function useInterestingBlogs(shown: Ref<boolean>) {
  const api = useReaderApi()
  const account = useAccount()
  const subscriptions = inject(blogSubscriptionsKey, null)
  const { data, status, refresh } = useAsyncData(
    interestingBlogsKey,
    async () => {
      if (!shown.value) return null
      const found = await loadInterestingBlogs(api())
      if (!found) throw new Error('The interesting blogs are unavailable')
      // The server offers only blogs the person may subscribe to: their buttons need no read of their own.
      void subscriptions?.offer(found.map((blog) => blog.id))
      return found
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
  const state = computed(() => interestingBlogsState(status.value, data.value))
  const blogs = computed(() => data.value ?? [])
  return { state, blogs, subscriptions, refresh }
}
