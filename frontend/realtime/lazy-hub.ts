// A hub connection that loads its code only on the first `start` (#697): a guest never opens the channel, so the
// SignalR chunk (about 56 KB) is neither downloaded nor run for them, and the site's start does not wait for it. The
// handlers the channel sets before `start` are kept and given to the real connection once it is built.
import type { HubLike, RealtimeEvent } from './channel'

export class LazyHub implements HubLike {
  private hub: HubLike | null = null
  private loading: Promise<HubLike> | null = null
  private stopped = false
  private readonly receivers: [string, (event: RealtimeEvent) => void][] = []
  private readonly reconnected: (() => void)[] = []
  private readonly closed: ((error?: Error) => void)[] = []

  constructor(private readonly build: () => Promise<HubLike>) {}

  async start(): Promise<void> {
    this.stopped = false
    const hub = await this.load()
    if (this.stopped) return
    await hub.start()
  }

  async stop(): Promise<void> {
    this.stopped = true
    await this.hub?.stop()
  }

  async invoke(method: string, ...args: unknown[]): Promise<unknown> {
    return (await this.load()).invoke(method, ...args)
  }

  on(method: string, handler: (event: RealtimeEvent) => void): void {
    this.receivers.push([method, handler])
    this.hub?.on(method, handler)
  }

  onreconnected(callback: () => void): void {
    this.reconnected.push(callback)
    this.hub?.onreconnected(callback)
  }

  onclose(callback: (error?: Error) => void): void {
    this.closed.push(callback)
    this.hub?.onclose(callback)
  }

  private load(): Promise<HubLike> {
    this.loading ??= this.build().then(
      (hub) => {
        for (const [method, handler] of this.receivers) hub.on(method, handler)
        for (const callback of this.reconnected) hub.onreconnected(callback)
        for (const callback of this.closed) hub.onclose(callback)
        this.hub = hub
        return hub
      },
      (error: unknown) => {
        // A failed chunk load (a flaky network) is tried again on the next start, like a failed connect.
        this.loading = null
        throw error
      },
    )
    return this.loading
  }
}
