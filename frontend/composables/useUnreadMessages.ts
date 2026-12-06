// The number of the person's unread messages (E13-02, ADR-0202): the counter of «Сообщения» in the left menu and on the
// phone's tab. Asked in the browser after the page shows (server/routes/bff/dialogs/unread.get.ts), so a page render
// never waits on it, and again when the person signs in or out. A guest and a failed read show no counter. Marking a
// dialog read and live updates come with the dialog screen (#192).
import { computed, watch } from 'vue'
import { dialogsApi, unreadMessagesOf } from '../api/messages'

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
  return { unread, refresh }
}
