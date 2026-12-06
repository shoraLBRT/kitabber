// E12-06 (#189, ADR-0200): browser push. The browser is asked for nothing until «Включить» is pressed; then the
// permission, the subscription with the site's key and saving it; «Выключить» removes it; the states hidden, loading,
// off, on, denied and a failure. The service worker shows what the site says about the notification, or «Новое
// уведомление», and a click opens the notification's page — only a path of the site.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PushToggle from '../../components/notifications/PushToggle.vue'
import { fallbackPushView, keyBytes, pushUrl, pushView, type PushApi } from '../../api/push'
import type { Notification } from '../../api/notifications'
import { usePushSubscription, type PushBrowser } from '../../composables/usePushSubscription'
import { useToast } from '../../composables/useToast'
import { installPushWorker, type PushWorkerScope } from '../../utils/push-worker'

const toast = useToast()
const sitePoint = 'BLHZVX9AzejQt21MqC9Dfm6CnP2JNL9KJ2VC9uGk1bZ6DZKfFZu7yMs8V3R9dpUBNuwcQHG2CxLWtE5BV8QrTsY'
const endpoint = 'https://push.example.test/send/1'

function fakeApi(overrides: Partial<PushApi> = {}): PushApi {
  return {
    key: vi.fn(async () => sitePoint),
    subscribe: vi.fn(async () => true),
    unsubscribe: vi.fn(async () => true),
    ...overrides,
  }
}

function fakeBrowser(
  options: {
    permission?: NotificationPermission
    answer?: NotificationPermission
    subscribed?: boolean
  } = {},
) {
  let subscribed = options.subscribed ?? false
  const unsubscribe = vi.fn(async () => {
    subscribed = false
    return true
  })
  const subscription = {
    endpoint,
    unsubscribe,
    toJSON: () => ({ endpoint, expirationTime: null, keys: { p256dh: 'p256dh', auth: 'auth' } }),
  }
  const browser = {
    permission: vi.fn(() => options.permission ?? 'default'),
    requestPermission: vi.fn(async () => options.answer ?? 'granted'),
    current: vi.fn(async () => (subscribed ? subscription : null)),
    subscribe: vi.fn(async () => {
      subscribed = true
      return subscription
    }),
  } satisfies PushBrowser
  return { browser, unsubscribe }
}

const notification: Notification = {
  id: '0195f3a0-0000-7000-8000-00000000e001',
  type: 'comment_reply',
  actor: {
    accountId: '0195f3a0-0000-7000-8000-000000000002',
    blogId: '0195f3a0-0000-7000-8000-0000000000b2',
    name: 'Борис',
    nickname: 'boris',
    avatarSources: [],
  },
  postId: '0195f3a0-0000-7000-8000-00000000a001',
  commentId: null,
  reactionKind: null,
  createdAt: '2026-12-06T12:00:00Z',
  read: false,
  blogId: null,
  group: '',
  actorCount: 1,
  moderation: null,
}

afterEach(() => toast.clear())

describe('usePushSubscription', () => {
  it('asks the browser for nothing until «Включить»', async () => {
    const { browser } = fakeBrowser()
    const push = usePushSubscription(fakeApi(), browser)

    await push.load()

    expect(push.state.value).toBe('off')
    expect(browser.requestPermission).not.toHaveBeenCalled()
    expect(browser.subscribe).not.toHaveBeenCalled()
  })

  it('subscribes with the site key and saves the subscription after «Включить»', async () => {
    const api = fakeApi()
    const { browser } = fakeBrowser()
    const push = usePushSubscription(api, browser)
    await push.load()

    expect(await push.enable()).toBe(true)

    expect(browser.requestPermission).toHaveBeenCalledOnce()
    expect(browser.subscribe).toHaveBeenCalledWith(keyBytes(sitePoint))
    expect(api.subscribe).toHaveBeenCalledWith({
      endpoint,
      expirationTime: null,
      keys: { p256dh: 'p256dh', auth: 'auth' },
    })
    expect(push.state.value).toBe('on')
  })

  it('stays off when the person refuses, and explains a refusal for good', async () => {
    const dismissed = fakeBrowser({ answer: 'default' })
    const later = usePushSubscription(fakeApi(), dismissed.browser)
    await later.load()
    await later.enable()
    expect(later.state.value).toBe('off')

    const refused = fakeBrowser({ answer: 'denied' })
    const never = usePushSubscription(fakeApi(), refused.browser)
    await never.load()
    await never.enable()
    expect(never.state.value).toBe('denied')
    expect(refused.browser.subscribe).not.toHaveBeenCalled()

    const blocked = usePushSubscription(fakeApi(), fakeBrowser({ permission: 'denied' }).browser)
    await blocked.load()
    expect(blocked.state.value).toBe('denied')
  })

  it('drops the browser subscription the site did not save', async () => {
    const { browser, unsubscribe } = fakeBrowser()
    const push = usePushSubscription(fakeApi({ subscribe: vi.fn(async () => false) }), browser)
    await push.load()

    expect(await push.enable()).toBe(false)

    expect(unsubscribe).toHaveBeenCalledOnce()
    expect(push.state.value).toBe('off')
  })

  it('removes the subscription on the site and in the browser after «Выключить»', async () => {
    const api = fakeApi()
    const { browser, unsubscribe } = fakeBrowser({ subscribed: true })
    const push = usePushSubscription(api, browser)
    await push.load()
    expect(push.state.value).toBe('on')

    expect(await push.disable()).toBe(true)

    expect(api.unsubscribe).toHaveBeenCalledWith(endpoint)
    expect(unsubscribe).toHaveBeenCalledOnce()
    expect(push.state.value).toBe('off')
  })

  it('is hidden without push in the browser or on the site', async () => {
    const none = usePushSubscription(fakeApi(), null)
    await none.load()
    expect(none.state.value).toBe('hidden')

    const off = usePushSubscription(fakeApi({ key: vi.fn(async () => null) }), fakeBrowser().browser)
    await off.load()
    expect(off.state.value).toBe('hidden')
  })
})

describe('PushToggle', () => {
  it('shows a skeleton, then «Включить», then «Выключить»', async () => {
    const api = fakeApi()
    const { browser } = fakeBrowser()
    const wrapper = mount(PushToggle, { props: { api, browser } })
    expect(wrapper.get('[data-testid="push-toggle"]').attributes('data-state')).toBe('loading')
    expect(wrapper.attributes('aria-busy')).toBe('true')
    await flushPromises()

    expect(wrapper.text()).toContain('Получайте уведомления в этом браузере')
    await wrapper.get('[data-testid="push-toggle-button"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('Push-уведомления включены в этом браузере.')
    expect(wrapper.get('[data-testid="push-toggle-button"]').text()).toBe('Выключить')
  })

  it('says why push is refused and offers no button', async () => {
    const wrapper = mount(PushToggle, {
      props: { api: fakeApi(), browser: fakeBrowser({ permission: 'denied' }).browser },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('Уведомления запрещены в настройках браузера')
    expect(wrapper.find('[data-testid="push-toggle-button"]').exists()).toBe(false)
  })

  it('tells a failure in a toast', async () => {
    const api = fakeApi({ subscribe: vi.fn(async () => false) })
    const wrapper = mount(PushToggle, { props: { api, browser: fakeBrowser().browser } })
    await flushPromises()

    await wrapper.get('[data-testid="push-toggle-button"]').trigger('click')
    await flushPromises()

    expect(toast.toasts.at(-1)?.message).toBe('Не удалось включить push-уведомления. Попробуйте ещё раз.')
    expect(wrapper.get('[data-testid="push-toggle"]').attributes('data-state')).toBe('off')
  })

  it('is not shown when push is off on the site', async () => {
    const wrapper = mount(PushToggle, {
      props: { api: fakeApi({ key: vi.fn(async () => null) }), browser: null },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="push-toggle"]').exists()).toBe(false)
  })
})

describe('what a push shows', () => {
  it('names the person and the action, and leads where the row leads', () => {
    expect(pushView(notification)).toEqual({
      title: 'Борис',
      body: 'ответил на ваш комментарий',
      url: `/u/-/${notification.postId}`,
    })
    expect(pushUrl({ ...notification, type: 'moderation_appeal_upheld' })).toBe('/appeals')
    // A row that leads nowhere opens the feed.
    expect(
      pushUrl({
        ...notification,
        type: 'new_subscriber',
        postId: null,
        actor: { ...notification.actor, blogId: null, nickname: null },
      }),
    ).toBe('/notifications')
    expect(fallbackPushView()).toEqual({ title: 'Новое уведомление', body: '', url: '/notifications' })
  })

  it('turns the key into its 65 bytes', () => {
    const bytes = keyBytes(sitePoint)
    expect(bytes).toHaveLength(65)
    expect(bytes[0]).toBe(4)
  })
})

describe('the push service worker', () => {
  function fakeScope(
    answer: (url: string) => Promise<Response>,
    windows: { url: string; focus: () => Promise<unknown> }[] = [],
  ) {
    const listeners = new Map<string, (event: never) => void>()
    const scope = {
      location: { origin: 'https://site.example.test' },
      registration: { showNotification: vi.fn(async () => {}) },
      clients: { matchAll: vi.fn(async () => windows), openWindow: vi.fn(async () => null) },
      addEventListener: (type: string, listener: (event: never) => void) => listeners.set(type, listener),
      fetch: vi.fn(answer),
    } satisfies PushWorkerScope
    installPushWorker(scope, { fallback: 'Новое уведомление' })
    async function fire(type: string, event: object) {
      let done: Promise<unknown> = Promise.resolve()
      listeners.get(type)!({ ...event, waitUntil: (p: Promise<unknown>) => (done = p) } as never)
      await done
    }
    return { scope, fire }
  }

  const json = (body: unknown, status = 200) =>
    Promise.resolve(
      new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } }),
    )

  it('shows what the site says about the notification', async () => {
    const { scope, fire } = fakeScope(() =>
      json({ title: 'Борис', body: 'ответил на ваш комментарий', url: '/u/-/1#comment-2' }),
    )

    await fire('push', { data: { json: () => ({ id: notification.id }) } })

    expect(scope.fetch).toHaveBeenCalledWith(`/bff/push/notifications/${notification.id}`, {
      credentials: 'same-origin',
    })
    expect(scope.registration.showNotification).toHaveBeenCalledWith('Борис', {
      body: 'ответил на ваш комментарий',
      tag: notification.id,
      data: { url: '/u/-/1#comment-2' },
    })
  })

  it('shows «Новое уведомление» when the site does not tell, and never leads off the site', async () => {
    const signedOut = fakeScope(() => json(null, 401))
    await signedOut.fire('push', { data: { json: () => ({ id: notification.id }) } })
    expect(signedOut.scope.registration.showNotification).toHaveBeenCalledWith('Новое уведомление', {
      body: '',
      tag: notification.id,
      data: { url: '/notifications' },
    })

    const foreign = fakeScope(() => json({ title: 'Борис', body: '', url: '//evil.example.test/' }))
    await foreign.fire('push', { data: { json: () => ({ id: notification.id }) } })
    expect(foreign.scope.registration.showNotification).toHaveBeenCalledWith(
      'Борис',
      expect.objectContaining({ data: { url: '/notifications' } }),
    )

    const empty = fakeScope(() => json({}))
    await empty.fire('push', { data: null })
    expect(empty.scope.fetch).not.toHaveBeenCalled()
    expect(empty.scope.registration.showNotification).toHaveBeenCalledWith(
      'Новое уведомление',
      expect.anything(),
    )
  })

  it('opens the page of the notification, or focuses the tab already there', async () => {
    const close = vi.fn()
    const opening = fakeScope(() => json({}))
    await opening.fire('notificationclick', { notification: { data: { url: '/u/-/1' }, close } })
    expect(close).toHaveBeenCalledOnce()
    expect(opening.scope.clients.openWindow).toHaveBeenCalledWith('https://site.example.test/u/-/1')

    const focus = vi.fn(async () => null)
    const focusing = fakeScope(() => json({}), [{ url: 'https://site.example.test/u/-/1', focus }])
    await focusing.fire('notificationclick', { notification: { data: { url: '/u/-/1' }, close } })
    expect(focus).toHaveBeenCalledOnce()
    expect(focusing.scope.clients.openWindow).not.toHaveBeenCalled()

    const offSite = fakeScope(() => json({}))
    await offSite.fire('notificationclick', {
      notification: { data: { url: 'https://evil.example.test/' }, close },
    })
    expect(offSite.scope.clients.openWindow).toHaveBeenCalledWith('https://site.example.test/notifications')
  })
})
