// The hub connection that loads SignalR only on the first start (#697): nothing is loaded before it, the handlers set
// before the load reach the real connection, a stop during the load keeps it closed, and a failed load is tried again.
import { describe, expect, it, vi } from 'vitest'
import type { HubLike, RealtimeEvent } from '../realtime/channel'
import { LazyHub } from '../realtime/lazy-hub'

function fakeHub() {
  const receivers: ((event: RealtimeEvent) => void)[] = []
  const reconnected: (() => void)[] = []
  const closed: ((error?: Error) => void)[] = []
  const hub = {
    start: vi.fn(async () => {}),
    stop: vi.fn(async () => {}),
    invoke: vi.fn(async () => 'done'),
    on: vi.fn((_method: string, handler: (event: RealtimeEvent) => void) => void receivers.push(handler)),
    onreconnected: vi.fn((callback: () => void) => void reconnected.push(callback)),
    onclose: vi.fn((callback: (error?: Error) => void) => void closed.push(callback)),
  } satisfies HubLike
  return { hub, receivers, reconnected, closed }
}

describe('lazy hub', () => {
  it('loads nothing until the first start, and loads once', async () => {
    const { hub } = fakeHub()
    const build = vi.fn(async () => hub)
    const lazy = new LazyHub(build)
    lazy.on('receive', () => {})
    await lazy.stop()
    expect(build).not.toHaveBeenCalled()

    await lazy.start()
    await lazy.start()
    expect(build).toHaveBeenCalledTimes(1)
    expect(hub.start).toHaveBeenCalledTimes(2)
    expect(await lazy.invoke('Subscribe', 'post:1')).toBe('done')
    expect(hub.invoke).toHaveBeenCalledWith('Subscribe', 'post:1')
  })

  it('gives the real connection the handlers set before and after the load', async () => {
    const { hub, receivers, reconnected, closed } = fakeHub()
    const lazy = new LazyHub(async () => hub)
    const early = vi.fn()
    lazy.on('receive', early)
    lazy.onreconnected(() => {})
    lazy.onclose(() => {})
    await lazy.start()
    lazy.on('receive', () => {})

    expect(receivers).toHaveLength(2)
    expect(reconnected).toHaveLength(1)
    expect(closed).toHaveLength(1)
    receivers[0]!({ topic: 'account:x', type: 'notification.created', data: null } as RealtimeEvent)
    expect(early).toHaveBeenCalledOnce()
  })

  it('does not connect when stopped while SignalR is loading', async () => {
    const { hub } = fakeHub()
    let loaded!: (value: HubLike) => void
    const lazy = new LazyHub(() => new Promise((resolve) => (loaded = resolve)))
    const started = lazy.start()
    await lazy.stop()
    loaded(hub)
    await started
    expect(hub.start).not.toHaveBeenCalled()
  })

  it('tries the load again after it failed', async () => {
    const { hub } = fakeHub()
    const build = vi
      .fn<() => Promise<HubLike>>()
      .mockRejectedValueOnce(new Error('chunk failed'))
      .mockResolvedValue(hub)
    const lazy = new LazyHub(build)
    await expect(lazy.start()).rejects.toThrow('chunk failed')
    await lazy.start()
    expect(build).toHaveBeenCalledTimes(2)
    expect(hub.start).toHaveBeenCalledOnce()
  })
})
