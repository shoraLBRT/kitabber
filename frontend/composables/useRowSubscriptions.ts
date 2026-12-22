// «Подписаться» in the rows of a list of blogs and topics (E04-06, ADR-0099; the search results of E14-03, ADR-0124):
// a press changes the row at once through /bff/subscription and goes back with a toast when the server refuses; a
// guest's press opens the sign-in window (ADR-0032). The list keeps its rows; `mark` sets a row's mark in them.
import { inject, ref } from 'vue'
import type { SubscriptionChange } from '../api/subscriptions'
import { t } from '../i18n'
import { blogSubscriptionsKey } from './useBlogSubscriptions'
import { topicMenuKey } from './useTopicMenu'

interface SubscribableRow {
  id: string
  subscribed: boolean
}

/** `action` names the pending action of a guest's press, so it is made once they are signed in. */
export function useRowSubscriptions(
  mark: (id: string, subscribed: boolean) => void,
  action: (id: string) => string = (id) => `subscribe-list:${id}`,
) {
  const requireAccount = useRequireAccount()
  const toast = useToast()
  // The feed cards and the post headers show the same mark (ADR-0227).
  const marks = inject(blogSubscriptionsKey, null)
  /** The rows whose subscription is being changed: their buttons wait. */
  const busy = ref<string[]>([])

  async function change(row: SubscribableRow) {
    if (busy.value.includes(row.id)) return
    const wanted = !row.subscribed
    busy.value = [...busy.value, row.id]
    mark(row.id, wanted)
    const result = await $fetch<SubscriptionChange>('/bff/subscription', {
      method: 'POST',
      body: { blogId: row.id, subscribed: wanted },
      // Shown before the server answers: leaving the page at once must not drop the request.
      keepalive: true,
    }).catch((): SubscriptionChange => ({ status: 'error' }))
    busy.value = busy.value.filter((id) => id !== row.id)
    if (result.status === 'done') {
      mark(row.id, result.state.subscribed)
      marks?.set(row.id, result.state.subscribed)
      // The left menu shows the subscribed topics (ADR-0088), as after the button of a page (useSubscription).
      void refreshNuxtData(topicMenuKey)
      return
    }
    mark(row.id, row.subscribed)
    toast.show(
      result.status === 'refused'
        ? result.message
        : result.status === 'unauthorized'
          ? t('subscription.signedOut')
          : t('subscription.failed'),
      { tone: 'error' },
    )
  }

  function toggle(row: SubscribableRow) {
    requireAccount(action(row.id), () => void change(row))
  }

  return { busy, toggle }
}
