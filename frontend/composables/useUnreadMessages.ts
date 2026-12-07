// The number of the person's unread messages (E13-02, ADR-0202): the counter of «Сообщения» in the left menu and on the
// phone's tab. Asked in the browser after the page shows (server/routes/bff/dialogs/unread.get.ts), so a page render
// never waits on it, and again when the person signs in or out. A guest and a failed read show no counter.
//
// Live (E13-03, ADR-0203): the account's topic brings `messages.sent` — a new message, in any dialog — and every open
// tab asks for the number again, and `messages.deleted` (E13-05) — the deleted one may have been unread; `dialogs.read` — a dialog read in some tab — carries the new number; a tab that
// reconnects after a break, whose events are lost, asks again too. A number set meanwhile (a dialog read while the
// question was on its way) wins over the answer, which may predate the read.
import { computed, onBeforeUnmount, onMounted, watch } from 'vue'
import {
  dialogReadType,
  dialogsApi,
  messageDeletedType,
  messageSentType,
  unreadMessagesOf,
} from '../api/messages'
import type { RealtimeChannel } from '../realtime/channel'

export const unreadMessagesKey = 'messages:unread'

export function useUnreadMessages() {
  const account = useAccount()
  const { data, refresh } = useAsyncData(
    unreadMessagesKey,
    async () => (account.value.signedIn ? (unreadMessagesOf(await dialogsApi().unread()) ?? 0) : 0),
    { server: false, lazy: true, default: () => 0 },
  )
  watch(
    () => account.value.signedIn,
    () => refresh(),
  )
  const unread = computed(() => (account.value.signedIn ? (data.value ?? 0) : 0))
  // Counts the numbers set: an answer to a question asked before the last one was set is stale and is dropped.
  const generation = useState(`${unreadMessagesKey}:generation`, () => 0)
  function set(count: number) {
    generation.value += 1
    data.value = count
  }
  async function ask() {
    if (!account.value.signedIn) return
    const asked = generation.value
    const count = unreadMessagesOf(await dialogsApi().unread())
    if (count !== null && generation.value === asked) data.value = count
  }
  return { unread, set, refresh, ask }
}

/**
 * Follows the changes of the unread messages in the own account's topic: `changed` on a new or a deleted message and after every
 * reconnect, `read` with the new number when a dialog is read. Returns the stop.
 */
export function followMessageChanges(
  channel: Pick<RealtimeChannel, 'on' | 'onReconnect'>,
  changed: () => void,
  read: (unread: number) => void,
): () => void {
  const offEvent = channel.on((event) => {
    if (!event.topic.startsWith('account:')) return
    if (event.type === messageSentType || event.type === messageDeletedType) changed()
    const unread = (event.data as { unread?: unknown } | null)?.unread
    if (event.type === dialogReadType && typeof unread === 'number') read(unread)
  })
  const offReconnect = channel.onReconnect(changed)
  return () => {
    offEvent()
    offReconnect()
  }
}

/** Keeps the counter of «Сообщения» live while the component (the layout) is mounted. */
export function useMessageChanges(): void {
  const channel = useRealtime()
  const { ask, set } = useUnreadMessages()
  let off: (() => void) | null = null
  onMounted(() => {
    if (channel) off = followMessageChanges(channel, () => void ask(), set)
  })
  onBeforeUnmount(() => off?.())
}
