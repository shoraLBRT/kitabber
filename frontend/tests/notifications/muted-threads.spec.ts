import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import NotificationList from '../../components/notifications/NotificationList.vue'
import PostMenu from '../../components/post/PostMenu.vue'
import type { MutedThreadsApi } from '../../api/muted-threads'
import type { Notification, NotificationsApi } from '../../api/notifications'
import { useToast } from '../../composables/useToast'
import { NuxtLink } from '../shell/fixtures'

// «Отписаться от треда» (E12-08, ADR-0214) in the menu of a notification and of a post: off, on again, a failure. Against the
// fake API: e2e/muted-threads.spec.ts.
const post = '0195f3a0-0000-7000-8000-00000000a001'
const toast = useToast()
const said = () => toast.toasts.value.map((item) => item.message)

function threads(overrides: Partial<MutedThreadsApi> = {}): MutedThreadsApi {
  return {
    state: vi.fn(async () => ({ status: 200, body: { muted: false } })),
    mute: vi.fn(async () => ({ status: 200, body: { muted: true } })),
    unmute: vi.fn(async () => ({ status: 200, body: { muted: false } })),
    ...overrides,
  }
}

let wrapper: ReturnType<typeof mount>
const label = (text: string) => wrapper.findAll('[role="menuitem"]').filter((item) => item.text() === text)
const choose = async (text: string) => {
  await label(text)[0]!.trigger('click')
  await flushPromises()
}

beforeEach(() => {
  vi.spyOn(window, 'matchMedia').mockImplementation(
    (media) =>
      ({
        matches: false,
        media,
        addEventListener: () => {},
        removeEventListener: () => {},
      }) as unknown as MediaQueryList,
  )
})
afterEach(() => {
  wrapper?.unmount()
  vi.restoreAllMocks()
  toast.clear()
})

describe('the menu of a notification', () => {
  const row = (id: string, overrides: Partial<Notification> = {}): Notification => ({
    id,
    type: 'comment_reply',
    actor: { accountId: 'a', blogId: 'b', name: 'Борис', nickname: 'boris', avatarSources: [] },
    postId: post,
    commentId: null,
    reactionKind: null,
    createdAt: '2026-11-26T10:00:00Z',
    read: true,
    group: id,
    actorCount: 1,
    threadMuted: false,
    ...overrides,
  })
  const menus = () => wrapper.findAll('[data-testid="notification-menu"] > button')

  async function open(api: MutedThreadsApi) {
    const items = [
      row('n1'),
      row('n2', { type: 'mention' }),
      row('n3', { type: 'reaction', threadMuted: null }),
      row('n4', { postId: 'another' }),
    ]
    const list = { load: async () => ({ status: 200, body: { items, nextCursor: null } }) }
    wrapper = mount(NotificationList, {
      props: { api: list as unknown as NotificationsApi, threads: api },
      attachTo: document.body,
      global: { components: { NuxtLink } },
    })
    await flushPromises()
  }

  it('is on the rows of comments alone and mutes every row of the post', async () => {
    const api = threads()
    await open(api)
    expect(menus()).toHaveLength(3)
    expect(menus()[0]!.attributes('aria-label')).toBe('Меню уведомления: Борис ответил на ваш комментарий')

    await menus()[0]!.trigger('click')
    await choose('Отписаться от треда')
    expect(api.mute).toHaveBeenCalledWith(post)
    expect(said()).toEqual(['Вы отписались от треда: о новых комментариях под этим постом не сообщим'])

    await menus()[2]!.trigger('click')
    expect(label('Отписаться от треда')).toHaveLength(1)
    await menus()[2]!.trigger('click')
    await menus()[1]!.trigger('click')
    await choose('Вернуть уведомления треда')
    expect(api.unmute).toHaveBeenCalledWith(post)
  })

  it('says that it failed and leaves the row as it was', async () => {
    await open(threads({ mute: async () => ({ status: 502 }) }))
    await menus()[0]!.trigger('click')
    await choose('Отписаться от треда')
    expect(said()).toEqual(['Не удалось изменить уведомления треда'])
    await menus()[0]!.trigger('click')
    expect(label('Отписаться от треда')).toHaveLength(1)
  })
})

describe('the menu of a post', () => {
  async function open(api: MutedThreadsApi, own = false, threadPostId: string | null = post) {
    wrapper = mount(PostMenu, {
      props: { own, path: '/u/boris/1', threadPostId, threads: api },
      attachTo: document.body,
      global: { stubs: { teleport: true } },
    })
    await flushPromises()
    await reopen()
  }
  const reopen = async () => {
    await wrapper.get('button[aria-label="Меню поста"]').trigger('click')
    await flushPromises()
  }

  it.each([true, false])('mutes the thread and brings it back (own post: %s)', async (own) => {
    let muted = false
    const api = threads({
      state: async () => ({ status: 200, body: { muted } }),
      mute: vi.fn(async () => ({ status: 200, body: { muted: (muted = true) } })),
    })
    await open(api, own)
    await choose('Отписаться от треда')
    expect(api.mute).toHaveBeenCalledWith(post)
    await reopen()
    await choose('Вернуть уведомления треда')
    expect(api.unmute).toHaveBeenCalledWith(post)
    expect(said()).toHaveLength(2)
  })

  it('opens with the state of the server', async () => {
    await open(threads({ state: async () => ({ status: 200, body: { muted: true } }) }))
    expect(label('Вернуть уведомления треда')).toHaveLength(1)
  })

  it('offers nothing to a guest and asks nothing', async () => {
    const api = threads()
    await open(api, false, null)
    expect(label('Отписаться от треда')).toHaveLength(0)
    expect(api.state).not.toHaveBeenCalled()
  })

  it('says that the session ended', async () => {
    await open(threads({ mute: async () => ({ status: 401 }) }))
    await choose('Отписаться от треда')
    expect(said()).toEqual(['Сессия закончилась. Войдите снова.'])
  })
})
