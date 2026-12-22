// «Подписаться» on the feed cards and in a post's header (E11-03a, FR-SUB, ADR-0227): one store of the person's marks
// for every page, so the cards of one blog or topic change together and agree with the header of its page. The marks are
// read in the browser, all blogs of a page in one request; the feeds themselves carry nothing of the reader. A guest
// reads nothing: every blog offers «Подписаться», the press opens the sign-in window (ADR-0032), and back on the page
// signed in the subscription is made by itself. A press shows the new state at once; a failure puts the old one back.
import { inject, onMounted, ref, watch, type InjectionKey } from 'vue'
import {
  maxSubscriptionMarks,
  type SubscriptionChange,
  type SubscriptionMark,
  type SubscriptionMarks,
} from '../api/subscriptions'
import { pendingActionWith, tabStorage, takePendingAction } from '../utils/pending-action'
import { t } from '../i18n'
import { topicMenuKey } from './useTopicMenu'

const actionPrefix = 'subscribe-post:'

/** The action a guest's press on a card or in a post's header remembers for the sign-in window. */
export function subscribeFromPostAction(blogId: string): string {
  return `${actionPrefix}${blogId}`
}

type Mark = Omit<SubscriptionMark, 'id'>

const guestMark: Mark = { subscribed: false, canSubscribe: true }

/** The marks of the blogs and topics shown on posts. */
export function useBlogSubscriptions() {
  const account = useAccount()
  const requireAccount = useRequireAccount()
  const route = useRoute()
  const toast = useToast()
  const marks = ref<Record<string, Mark>>({})
  /** The blogs whose change the server has not answered yet. */
  const busy = ref(new Set<string>())
  // How many times a blog was changed here: a read that started before a change does not undo it.
  const changes = new Map<string, number>()

  // Another person, or none, has other subscriptions: what was read is forgotten.
  watch(
    () => account.value.signedIn,
    () => {
      marks.value = {}
    },
  )

  /** The blog's mark; `null` while a signed-in person's one is not known. */
  function of(blogId: string): Mark | null {
    return account.value.signedIn ? (marks.value[blogId] ?? null) : guestMark
  }

  function isBusy(blogId: string): boolean {
    return busy.value.has(blogId)
  }

  /** Takes over a subscription changed here or by another button: a blog's header, a row of a list. */
  function set(blogId: string, subscribed: boolean) {
    changes.set(blogId, (changes.get(blogId) ?? 0) + 1)
    marks.value[blogId] = { canSubscribe: marks.value[blogId]?.canSubscribe ?? true, subscribed }
  }

  async function change(blogId: string, subscribed: boolean) {
    const before = marks.value[blogId] ?? guestMark
    if (busy.value.has(blogId) || before.subscribed === subscribed) return
    // A guest's press may turn out to be on their own blog.
    if (subscribed && !before.canSubscribe) return
    busy.value.add(blogId)
    set(blogId, subscribed)
    const result = await $fetch<SubscriptionChange>('/bff/subscription', {
      method: 'POST',
      body: { blogId, subscribed },
      // Shown before the server answers: leaving the page at once must not drop the request.
      keepalive: true,
    }).catch((): SubscriptionChange => ({ status: 'error' }))
    busy.value.delete(blogId)
    if (result.status === 'done') {
      set(blogId, result.state.subscribed)
      // The menu lists the subscribed topics (E11-02, ADR-0088).
      void refreshNuxtData(topicMenuKey)
      return
    }
    set(blogId, before.subscribed)
    toast.show(
      result.status === 'refused'
        ? result.message
        : result.status === 'unauthorized'
          ? t('subscription.signedOut')
          : t('subscription.failed'),
      { tone: 'error' },
    )
  }

  /** A press: subscribed or not the other way; a guest gets the sign-in window. */
  function toggle(blogId: string) {
    requireAccount(subscribeFromPostAction(blogId), () => void change(blogId, !of(blogId)?.subscribed))
  }

  // The subscription a guest asked for before the sign-in on this page: made once the marks are read. The blog may not be
  // on the page any more («Интересные блоги» leaves out the person's own one): its mark is then read first.
  async function resume() {
    const action = pendingActionWith(tabStorage(), actionPrefix)
    if (!action || !takePendingAction(tabStorage(), action, route.fullPath)) return
    const blogId = action.slice(actionPrefix.length)
    if (!marks.value[blogId]) await read([blogId])
    await change(blogId, true)
  }

  /** Reads the marks of the blogs; false when some could not be read: their buttons stay hidden until they are. */
  async function load(blogIds: readonly string[]): Promise<boolean> {
    if (!account.value.signedIn) return true
    const done = await read(blogIds)
    await resume()
    return done
  }

  /**
   * Takes the blogs the server offers this person to subscribe to (E14-07, ADR-0233): they are known to be neither
   * followed nor their own, so nothing is read. A mark already here, such as a press made meanwhile, stays.
   */
  async function offer(blogIds: readonly string[]): Promise<void> {
    if (!account.value.signedIn) return
    for (const id of blogIds) marks.value[id] ??= { ...guestMark }
    await resume()
  }

  async function read(blogIds: readonly string[]): Promise<boolean> {
    let done = true
    for (let at = 0; at < blogIds.length; at += maxSubscriptionMarks) {
      const started = new Map(changes)
      const found = await $fetch<SubscriptionMarks>('/bff/subscription-marks', {
        query: { ids: blogIds.slice(at, at + maxSubscriptionMarks) },
      }).catch(() => null)
      if (!found) done = false
      for (const { id, ...mark } of found?.blogs ?? [])
        if (changes.get(id) === started.get(id)) marks.value[id] = mark
        else if (marks.value[id]) marks.value[id].canSubscribe = mark.canSubscribe
    }
    return done
  }

  return { of, isBusy, set, toggle, load, offer }
}

export type BlogSubscriptions = ReturnType<typeof useBlogSubscriptions>

/** The store, provided once by app.vue. Without it (a component on its own) no button is offered. */
export const blogSubscriptionsKey: InjectionKey<BlogSubscriptions> = Symbol('blog-subscriptions')

/**
 * The store for a list of posts or a post whose blogs are `blogIds`: each blog is read once per opened page, so a
 * subscription changed elsewhere meanwhile shows, and the blogs of a feed's next page in one request of their own.
 */
export function useSubscriptionMarks(blogIds: () => readonly string[]): BlogSubscriptions | null {
  const store = inject(blogSubscriptionsKey, null)
  const asked = new Set<string>()
  onMounted(() => {
    watch(
      blogIds,
      async (ids) => {
        const fresh = [...new Set(ids)].filter((id) => !asked.has(id))
        if (!store || fresh.length === 0) return
        for (const id of fresh) asked.add(id)
        // What was not read is asked again with the next page.
        if (!(await store.load(fresh))) for (const id of fresh) asked.delete(id)
      },
      { immediate: true },
    )
  })
  return store
}
