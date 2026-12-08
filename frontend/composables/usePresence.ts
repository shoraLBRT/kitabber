// «онлайн» of a person (E04-09, ADR-0231) over the realtime channel, the only place it comes from: the topic
// `presence:<account>` answers with the status as soon as the page subscribes, and again when it changes. The server
// decides who may see it and answers «not online» to everyone else. A guest has no channel and sees nobody.
import { computed, onBeforeUnmount, onMounted, ref, watch, type Ref } from 'vue'
import type { RealtimeChannel } from '../realtime/channel'
import { useRealtime } from './useRealtime'

/** PresenceMonitor.ChangedEvent in backend/src/Realtime. */
export const presenceChanged = 'presence.changed'

/** Whether `account()` is online now; null watches nobody. */
export function usePresence(
  account: () => string | null | undefined,
  channel: RealtimeChannel | null = useRealtime(),
): Readonly<Ref<boolean>> {
  // Kept with its account, so the status of one blog never shows on the next one.
  const online = ref<{ account: string; online: boolean } | null>(null)
  const mounted = ref(false)
  onMounted(() => (mounted.value = true))
  onBeforeUnmount(() => (mounted.value = false))

  if (channel)
    watch(
      () => (mounted.value ? (account() ?? null) : null),
      (id, _, onCleanup) => {
        online.value = null
        if (!id) return
        const topic = `presence:${id}`
        const off = channel.on((event) => {
          if (event.type === presenceChanged)
            online.value = {
              account: id,
              online: (event.data as { online?: unknown } | null)?.online === true,
            }
        }, topic)
        void channel.subscribe(topic)
        onCleanup(() => {
          off()
          void channel.unsubscribe(topic)
        })
      },
      { flush: 'sync' },
    )

  return computed(() => online.value !== null && online.value.account === account() && online.value.online)
}
