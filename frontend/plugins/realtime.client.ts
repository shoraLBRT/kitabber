// The realtime channel in the browser (E01-11, ADR-0019) as `useNuxtApp().$realtime` (composables/useRealtime.ts).
// It opens while the person is signed in. The hub is at `public.apiBase` + /hubs/realtime (the same origin behind the
// stand's proxy); the ticket comes from the site's own server route, which holds the access token (ADR-0018).
// SignalR is loaded only when the channel first starts (realtime/lazy-hub.ts, #697): a guest never downloads it.
import { RealtimeChannel, type HubLike } from '~/realtime/channel'
import { LazyHub } from '~/realtime/lazy-hub'
import { breakHydration } from '~/utils/deferred-hydration'

export const hubPath = '/hubs/realtime'

async function ticket(): Promise<string | null> {
  try {
    const issued = await $fetch<{ ticket: string }>('/auth/realtime-ticket', { method: 'POST' })
    return issued.ticket
  } catch (error) {
    if ((error as { statusCode?: number }).statusCode === 401) return null
    throw error
  }
}

export default defineNuxtPlugin(async (nuxtApp) => {
  const config = useRuntimeConfig()
  const account = useAccount()
  const channel = new RealtimeChannel({
    ticket,
    connect: ({ accessTokenFactory, retry }) =>
      new LazyHub(async () => {
        const signalr = await import('@microsoft/signalr')
        return (
          new signalr.HubConnectionBuilder()
            .withUrl(`${config.public.apiBase}${hubPath}`, {
              accessTokenFactory,
              // The ticket authenticates; no cookie goes to the API.
              withCredentials: false,
            })
            .withAutomaticReconnect(retry)
            // A break is silent for the reader (docs/ui/comments.md); the console stays clean too.
            .configureLogging(import.meta.dev ? signalr.LogLevel.Information : signalr.LogLevel.None)
            .build() as unknown as HubLike
        )
      }),
  })
  watch(
    () => account.value.signedIn,
    (signedIn) => (signedIn ? channel.start() : void channel.stop()),
    { immediate: true },
  )
  // The start of the site and the start of its hydration stay two tasks (ADR-0264): the wait for the SignalR chunk
  // used to split them by chance, and one long task would raise Total Blocking Time.
  await breakHydration(nuxtApp.isHydrating === true)
  return { provide: { realtime: channel } }
})
