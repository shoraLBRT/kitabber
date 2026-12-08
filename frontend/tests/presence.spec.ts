// «онлайн» on the client (E04-09, #213, ADR-0231): the page watches the topic `presence:<account>`, follows its events,
// and never shows the status of one person on the page of another. Who may see it is the server's answer
// (backend PresenceApiTests); the browser end to end is in e2e/online-status.spec.ts.
import { mount } from '@vue/test-utils'
import { defineComponent, h, nextTick, ref } from 'vue'
import { describe, expect, it, vi } from 'vitest'
import { usePresence } from '../composables/usePresence'
import type { RealtimeChannel, RealtimeEvent, RealtimeHandler } from '../realtime/channel'

const anna = '0195f3a0-0000-7000-8000-000000000001'
const boris = '0195f3a0-0000-7000-8000-000000000002'

function fakeChannel() {
  const handlers = new Map<string, RealtimeHandler>()
  return {
    handlers,
    on: vi.fn((handler: RealtimeHandler, topic: string) => {
      handlers.set(topic, handler)
      return () => handlers.delete(topic)
    }),
    subscribe: vi.fn(async () => {}),
    unsubscribe: vi.fn(async () => {}),
    push(account: string, data: unknown, type = 'presence.changed') {
      const topic = `presence:${account}`
      handlers.get(topic)?.({ topic, type, data } satisfies RealtimeEvent)
    },
  }
}

function watcher(channel: ReturnType<typeof fakeChannel> | null, first: string | null) {
  const account = ref(first)
  const wrapper = mount(
    defineComponent(() => {
      const online = usePresence(() => account.value, channel as unknown as RealtimeChannel | null)
      return () => h('p', String(online.value))
    }),
  )
  return { account, wrapper }
}

describe('usePresence', () => {
  it('follows the status over the channel while the page is open', async () => {
    const channel = fakeChannel()
    const { wrapper } = watcher(channel, anna)
    expect(channel.subscribe).toHaveBeenCalledExactlyOnceWith(`presence:${anna}`)
    expect(wrapper.text()).toBe('false')

    channel.push(anna, { online: true })
    await nextTick()
    expect(wrapper.text()).toBe('true')
    channel.push(anna, { online: false })
    await nextTick()
    expect(wrapper.text()).toBe('false')

    wrapper.unmount()
    expect(channel.unsubscribe).toHaveBeenCalledExactlyOnceWith(`presence:${anna}`)
    expect(channel.handlers.size).toBe(0)
  })

  it('takes only a plain «online» for online', async () => {
    const channel = fakeChannel()
    const { wrapper } = watcher(channel, anna)
    channel.push(anna, { online: true }, 'something.else')
    channel.push(anna, null)
    channel.push(anna, { online: 'yes' })
    await nextTick()
    expect(wrapper.text()).toBe('false')
  })

  it('does not carry the status over to the next blog', async () => {
    const channel = fakeChannel()
    const { account, wrapper } = watcher(channel, anna)
    channel.push(anna, { online: true })
    account.value = boris
    await nextTick()
    expect(wrapper.text()).toBe('false')
    expect(channel.unsubscribe).toHaveBeenCalledWith(`presence:${anna}`)
    expect(channel.subscribe).toHaveBeenLastCalledWith(`presence:${boris}`)
  })

  it('watches nobody for a guest and on the page of a topic', () => {
    expect(watcher(null, anna).wrapper.text()).toBe('false')
    const channel = fakeChannel()
    watcher(channel, null)
    expect(channel.subscribe).not.toHaveBeenCalled()
  })
})
