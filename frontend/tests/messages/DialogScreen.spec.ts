// E13-03 (#192, ADR-0203): the dialog screen — loading, empty, failed and missing states; the messages oldest first
// with the earlier page by the cursor; a new message from the realtime channel shown once and marking the dialog read;
// the newest page read again after a reconnect; a send shown at once, sent again with the same key while the answer is
// lost, kept once, and «Отправить ещё раз» when every try failed — and the live counter of «Сообщения». E13-08 (#193,
// ADR-0204): a message the recipient does not let in is not retried, and the screen says why. E13-06 (#207, ADR-0217): the
// own messages are «доставлено» or «прочитано», and a hidden tab reads nothing.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import DialogScreen from '../../components/messages/DialogScreen.vue'
import {
  deliveryOf,
  mergeMessages,
  pendingMessage,
  retryableSend,
  sendRefusal,
  sendWithRetry,
  type DialogApi,
  type DialogInfo,
  type DialogsOutcome,
  type DirectMessage,
} from '../../api/messages'
import { followMessageChanges } from '../../composables/useUnreadMessages'
import type { RealtimeEvent, RealtimeHandler } from '../../realtime/channel'
import { global } from '../shell/fixtures'

const dialogId = '0195f3a0-0000-7000-8000-00000000d001'
const peer = '0195f3a0-0000-7000-8000-00000000d101'
const me = '0195f3a0-0000-7000-8000-000000000001'

const info: DialogInfo = {
  id: dialogId,
  peerAccountId: peer,
  createdAt: '2026-12-06T10:00:00Z',
  lastMessageAt: '2026-12-06T10:02:00Z',
  peer: { accountId: peer, blogId: null, name: 'Борис', nickname: 'boris', avatarSources: [] },
  peerReadUpTo: null,
}

function message(n: number, sender = peer, clientId: string | null = null): DirectMessage {
  return {
    id: `0195f3a0-0000-7000-8000-00000000e00${n}`,
    dialogId,
    senderAccountId: sender,
    text: `Сообщение ${n}`,
    sentAt: `2026-12-06T10:0${n}:00Z`,
    clientId,
    images: [],
    editedAt: null,
    editableUntil: `2026-12-07T10:0${n}:00Z`,
  }
}

function fakeApi(overrides: Partial<DialogApi> = {}): DialogApi {
  return {
    start: vi.fn(async () => ({ status: 0 })),
    sendTo: vi.fn(async () => ({ status: 0 })),
    dialog: vi.fn(async () => ({ status: 200, body: info })),
    messages: vi.fn(async (_id: string, cursor?: string | null) =>
      cursor === 'c1'
        ? { status: 200, body: { items: [message(1)], nextCursor: null } }
        : { status: 200, body: { items: [message(3), message(2, me)], nextCursor: 'c1' } },
    ),
    send: vi.fn(async (_id: string, text: string, clientId: string) => ({
      status: 201,
      body: { ...message(5, me, clientId), text },
    })),
    markRead: vi.fn(async () => ({ status: 200, body: { unread: 0, dialogs: 0 } })),
    upload: vi.fn(async () => ({ status: 'error' as const })),
    edit: vi.fn(async () => ({ status: 0 })),
    remove: vi.fn(async () => ({ status: 0 })),
    ...overrides,
  }
}

function fakeChannel() {
  const handlers = new Set<RealtimeHandler>()
  const reconnects = new Set<() => void>()
  return {
    on: vi.fn((handler: RealtimeHandler) => {
      handlers.add(handler)
      return () => handlers.delete(handler)
    }),
    onReconnect: vi.fn((handler: () => void) => {
      reconnects.add(handler)
      return () => reconnects.delete(handler)
    }),
    emit(event: RealtimeEvent) {
      for (const handler of handlers) handler(event)
    },
    reconnect() {
      for (const handler of reconnects) handler()
    },
  }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.restoreAllMocks()
})

async function mounted(api: DialogApi, extra: Record<string, unknown> = {}) {
  let key = 0
  wrapper = mount(DialogScreen, {
    props: { api, dialogId, newKey: () => `0195f3a0-0000-7000-8000-0000000c000${++key}`, ...extra },
    attachTo: document.body,
    global,
  })
  await flushPromises()
  return wrapper
}

const texts = (w: VueWrapper) => w.findAll('[data-testid="dialog-message"]').map((m) => m.find('p').text())

describe('DialogScreen', () => {
  it('shows a skeleton until the dialog is read, then the peer and the messages oldest first, and marks it read', async () => {
    let finish: (outcome: DialogsOutcome) => void = () => {}
    const api = fakeApi({ dialog: vi.fn(() => new Promise<DialogsOutcome>((r) => (finish = r))) })
    const read = vi.fn()
    const w = await mounted(api, { onRead: read })
    expect(w.find('[data-testid="dialog-loading"]').exists()).toBe(true)
    expect(w.get('[role="status"]').text()).toBe('Загрузка сообщений')

    finish({ status: 200, body: info })
    await flushPromises()
    expect(w.get('[data-testid="dialog-peer"]').text()).toBe('Борис')
    expect(texts(w)).toEqual(['Сообщение 2', 'Сообщение 3'])
    const shown = w.findAll('[data-testid="dialog-message"]')
    expect(shown.map((m) => m.attributes('data-own'))).toEqual(['true', 'false'])
    expect(w.get('[role="log"]').attributes('aria-label')).toBe('Сообщения')
    expect(api.markRead).toHaveBeenCalledWith(dialogId)
    expect(read).toHaveBeenCalledWith(0)

    await w.get('[data-testid="dialog-older"]').trigger('click')
    await flushPromises()
    expect(api.messages).toHaveBeenLastCalledWith(dialogId, 'c1')
    expect(texts(w)).toEqual(['Сообщение 1', 'Сообщение 2', 'Сообщение 3'])
    expect(w.find('[data-testid="dialog-older"]').exists()).toBe(false)
  })

  it('says when there are no messages, when the dialog is not the person’s, and offers «Повторить» on a failure', async () => {
    const empty = await mounted(
      fakeApi({ messages: vi.fn(async () => ({ status: 200, body: { items: [], nextCursor: null } })) }),
    )
    expect(empty.get('[data-testid="dialog-empty"]').text()).toContain('Сообщений пока нет')
    empty.unmount()

    const missing = await mounted(fakeApi({ dialog: vi.fn(async () => ({ status: 404 })) }))
    expect(missing.get('[data-testid="dialog-missing"]').text()).toContain('Такого диалога нет')
    expect(missing.find('[data-testid="dialog-composer"]').exists()).toBe(false)
    missing.unmount()

    const messages = vi.fn(async (): Promise<DialogsOutcome> => ({ status: 0 }))
    const api = fakeApi({ messages })
    const w = await mounted(api)
    expect(w.get('[data-testid="dialog-error"]').text()).toContain('Не удалось загрузить переписку')
    expect(api.markRead).not.toHaveBeenCalled()
    messages.mockResolvedValueOnce({ status: 200, body: { items: [message(1)], nextCursor: null } })
    await w.get('[data-testid="dialog-error"] button').trigger('click')
    await flushPromises()
    expect(texts(w)).toEqual(['Сообщение 1'])
  })

  it('adds a message from the channel once, marks the dialog read, and ignores other dialogs', async () => {
    const channel = fakeChannel()
    const api = fakeApi()
    const w = await mounted(api, { channel })
    vi.mocked(api.markRead).mockClear()
    const event = (data: DirectMessage) => ({ topic: `account:${me}`, type: 'messages.sent', data })

    channel.emit(event(message(4)))
    channel.emit(event(message(4)))
    channel.emit(event({ ...message(6), dialogId: '0195f3a0-0000-7000-8000-00000000d002' }))
    await flushPromises()
    expect(texts(w)).toEqual(['Сообщение 2', 'Сообщение 3', 'Сообщение 4'])
    expect(api.markRead).toHaveBeenCalledTimes(1)

    // After a break the newest page is read again: what was said meanwhile shows.
    vi.mocked(api.messages).mockResolvedValueOnce({
      status: 200,
      body: { items: [message(7), message(4), message(3), message(2, me), message(1)], nextCursor: 'c1' },
    })
    channel.reconnect()
    await flushPromises()
    expect(texts(w).slice(1)).toEqual(['Сообщение 2', 'Сообщение 3', 'Сообщение 4', 'Сообщение 7'])
    expect(api.markRead).toHaveBeenCalledTimes(2)

    w.unmount()
    expect(channel.on).toHaveBeenCalledTimes(1)
    wrapper = undefined
  })

  it('shows a sent message at once and keeps it once when the event comes before the answer', async () => {
    const channel = fakeChannel()
    let answer: (outcome: DialogsOutcome) => void = () => {}
    const api = fakeApi({ send: vi.fn(() => new Promise<DialogsOutcome>((r) => (answer = r))) })
    const w = await mounted(api, { channel })

    await w.get('[data-testid="dialog-text"]').setValue('  Привет!  ')
    await w.get('[data-testid="dialog-text"]').trigger('keydown', { key: 'Enter' })
    await flushPromises()
    const key = '0195f3a0-0000-7000-8000-0000000c0001'
    expect(api.send).toHaveBeenCalledWith(dialogId, 'Привет!', key, [])
    expect((w.get('[data-testid="dialog-text"]').element as HTMLTextAreaElement).value).toBe('')
    const last = () => w.findAll('[data-testid="dialog-message"]').at(-1)!
    expect(last().attributes('data-state')).toBe('sending')
    expect(last().text()).toContain('Отправляется')

    const kept = { ...message(5, me, key), text: 'Привет!' }
    channel.emit({ topic: `account:${me}`, type: 'messages.sent', data: kept })
    answer({ status: 201, body: kept })
    await flushPromises()
    expect(texts(w)).toEqual(['Сообщение 2', 'Сообщение 3', 'Привет!'])
    expect(last().attributes('data-state')).toBe('sent')
  })

  it('sends again with the same key while the answer is lost, and offers «Отправить ещё раз» when every try failed', async () => {
    const send = vi
      .fn<DialogApi['send']>()
      .mockResolvedValueOnce({ status: 0 })
      .mockResolvedValueOnce({ status: 502 })
      .mockImplementationOnce(async (_id, text, clientId) => ({
        status: 201,
        body: { ...message(5, me, clientId), text },
      }))
    const wait = vi.fn(async () => {})
    const w = await mounted(fakeApi({ send }), { wait })

    await w.get('[data-testid="dialog-text"]').setValue('Дойдёт')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    expect(send).toHaveBeenCalledTimes(3)
    expect(new Set(send.mock.calls.map((c) => c[2])).size).toBe(1)
    expect(texts(w).filter((t) => t === 'Дойдёт')).toHaveLength(1)

    send.mockResolvedValue({ status: 0 })
    await w.get('[data-testid="dialog-text"]').setValue('Не дойдёт')
    await w.get('[data-testid="dialog-send"]').trigger('submit')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    const failed = w.findAll('[data-testid="dialog-message"]').at(-1)!
    expect(failed.attributes('data-state')).toBe('failed')
    expect(failed.text()).toContain('Не отправлено.')

    send.mockImplementationOnce(async (_id, text, clientId) => ({
      status: 200,
      body: { ...message(6, me, clientId), text },
    }))
    const key = send.mock.calls.at(-1)![2]
    await failed.get('[data-testid="dialog-resend"]').trigger('click')
    await flushPromises()
    expect(send.mock.calls.at(-1)![2]).toBe(key)
    expect(w.findAll('[data-testid="dialog-message"]').at(-1)!.attributes('data-state')).toBe('sent')
  })

  it('does not retry a message the recipient does not let in, and says why', async () => {
    const send = vi.fn<DialogApi['send']>().mockResolvedValue({
      status: 403,
      body: { status: 403, code: 'messages.recipient_blocked' },
    })
    const wait = vi.fn(async () => {})
    const w = await mounted(fakeApi({ send }), { wait })

    await w.get('[data-testid="dialog-text"]').setValue('Привет')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    expect(send).toHaveBeenCalledTimes(1)
    expect(wait).not.toHaveBeenCalled()
    const refused = w.findAll('[data-testid="dialog-message"]').at(-1)!
    expect(refused.attributes('data-state')).toBe('refused')
    expect(refused.text()).toContain('Не отправлено.')
    expect(refused.find('[data-testid="dialog-resend"]').exists()).toBe(false)
    expect(w.get('[data-testid="dialog-refused"]').text()).toBe(
      'Пользователь ограничил вам отправку сообщений.',
    )

    send.mockResolvedValueOnce({ status: 403, body: { code: 'messages.recipient_subscriptions_only' } })
    await w.get('[data-testid="dialog-text"]').setValue('Ещё')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    expect(w.get('[data-testid="dialog-refused"]').text()).toBe(
      'Пользователь принимает сообщения только от тех, на кого подписан.',
    )
  })

  // E13-09, ADR-0218.
  it('gives back to the field what the antispam refused, unless the next message is being written', async () => {
    const answer = { status: 403, body: { code: 'messages.repeated_text' } }
    const send = vi.fn(async (): Promise<DialogsOutcome> => answer)
    const w = await mounted(fakeApi({ send }))
    const field = w.get<HTMLTextAreaElement>('[data-testid="dialog-text"]')
    const before = w.findAll('[data-testid="dialog-message"]').length
    await field.setValue('Один текст всем')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    expect(send).toHaveBeenCalledTimes(1)
    expect(field.element.value).toBe('Один текст всем')
    expect(w.findAll('[data-testid="dialog-message"]')).toHaveLength(before)
    expect(w.get('[data-testid="dialog-refused"]').text()).toBe(
      'Вы уже отправили этот текст нескольким людям. Измените его или напишите позже.',
    )

    let refuse: (answer: DialogsOutcome) => void = () => {}
    send.mockImplementationOnce(() => new Promise((resolve) => (refuse = resolve)))
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await field.setValue('Следующее')
    refuse(answer)
    await flushPromises()
    expect(field.element.value).toBe('Следующее')
    const kept = w.findAll('[data-testid="dialog-message"]').at(-1)!
    expect(kept.attributes('data-state')).toBe('refused')
    expect(kept.text()).toContain('Один текст всем')
  })

  it('does not send an empty or too long message', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    await w.get('[data-testid="dialog-text"]').setValue('   ')
    expect(w.get('[data-testid="dialog-send"]').attributes('disabled')).toBeDefined()
    await w.get('[data-testid="dialog-text"]').setValue('я'.repeat(4001))
    expect(w.get('[role="alert"]').text()).toMatch(/^Сообщение длиннее 4\s?000 символов\.$/u)
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    expect(api.send).not.toHaveBeenCalled()
  })
})

describe('the marks of the own messages', () => {
  const marks = (w: VueWrapper) => w.findAll('[data-testid="dialog-message-status"]').map((m) => m.text())
  const read = (readUpTo: string, dialog = dialogId) => ({
    topic: `account:${me}`,
    type: 'messages.read',
    data: { dialogId: dialog, readUpTo },
  })
  const page = (...items: DirectMessage[]) =>
    vi.fn(async () => ({ status: 200, body: { items, nextCursor: null } }))

  it('say «доставлено», then «прочитано» once the other person opens the dialog; theirs have none', async () => {
    const channel = fakeChannel()
    const api = fakeApi({ messages: page(message(4, me), message(3), message(2, me)) })
    const w = await mounted(api, { channel })
    expect(marks(w)).toEqual(['· доставлено', '· доставлено'])

    channel.emit(read(message(4).sentAt, '0195f3a0-0000-7000-8000-00000000d002'))
    await flushPromises()
    expect(marks(w)).toEqual(['· доставлено', '· доставлено'])
    channel.emit(read(message(2).sentAt))
    await flushPromises()
    expect(marks(w)).toEqual(['· прочитано', '· доставлено'])
    channel.emit(read(message(4).sentAt))
    // An event that came late takes nothing back.
    channel.emit(read(message(2).sentAt))
    await flushPromises()
    expect(marks(w)).toEqual(['· прочитано', '· прочитано'])
  })

  it('come with the dialog, with an answer and after a break of the channel', async () => {
    const channel = fakeChannel()
    const dialog = vi.fn(async () => ({ status: 200, body: { ...info, peerReadUpTo: message(1).sentAt } }))
    const items = [message(5, me), message(3, me), message(1, me)]
    const w = await mounted(fakeApi({ dialog, messages: page(...items) }), { channel })
    expect(marks(w)).toEqual(['· прочитано', '· доставлено', '· доставлено'])

    channel.emit({ topic: `account:${me}`, type: 'messages.sent', data: message(4) })
    await flushPromises()
    expect(marks(w)).toEqual(['· прочитано', '· прочитано', '· доставлено'])

    dialog.mockResolvedValue({ status: 200, body: { ...info, peerReadUpTo: message(5).sentAt } })
    channel.reconnect()
    await flushPromises()
    expect(marks(w)).toEqual(['· прочитано', '· прочитано', '· прочитано'])
  })

  it('are not on a message that is still being sent or was not', async () => {
    const send = vi.fn(async (): Promise<DialogsOutcome> => ({ status: 400 }))
    const w = await mounted(fakeApi({ send, messages: page() }))
    await w.get('[data-testid="dialog-text"]').setValue('Привет')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    expect(marks(w)).toEqual([])
    await flushPromises()
    expect(w.get('[data-testid="dialog-message"]').attributes('data-state')).toBe('failed')
    expect(marks(w)).toEqual([])
  })

  it('are not given by a hidden tab: the dialog is read when the tab is looked at', async () => {
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden')
    const channel = fakeChannel()
    const api = fakeApi()
    const w = await mounted(api, { channel })
    channel.emit({ topic: `account:${me}`, type: 'messages.sent', data: message(4) })
    await flushPromises()
    expect(texts(w)).toContain('Сообщение 4')
    expect(api.markRead).not.toHaveBeenCalled()

    visibility.mockReturnValue('visible')
    document.dispatchEvent(new Event('visibilitychange'))
    document.dispatchEvent(new Event('visibilitychange'))
    await flushPromises()
    expect(api.markRead).toHaveBeenCalledTimes(1)
  })

  it('compare times: the fraction of a second may be longer in one of them', () => {
    expect(deliveryOf('2026-12-06T10:00:00.1234567Z', '2026-12-06T10:00:00.123456Z')).toBe('read')
    expect(deliveryOf('2026-12-06T10:00:00.5Z', '2026-12-06T10:00:00Z')).toBe('delivered')
    expect(deliveryOf('2026-12-06T10:00:00Z', null)).toBe('delivered')
  })
})

describe('message helpers', () => {
  it('keep each message once, oldest first, and the pending ones last until kept', () => {
    const pending = pendingMessage(dialogId, 'Ещё', 'k1', new Date('2026-12-06T10:09:00Z'))
    const merged = mergeMessages([message(3), pending], [message(1), message(3)])
    expect(merged.map((m) => m.id)).toEqual([message(1).id, message(3).id, 'pending:k1'])
    const kept = mergeMessages(merged, [{ ...message(4, me, 'k1'), text: 'Ещё' }])
    expect(kept.map((m) => m.text)).toEqual(['Сообщение 1', 'Сообщение 3', 'Ещё'])
    expect(kept.some((m) => m.state)).toBe(false)
  })

  it('read the recipient’s refusal from a 403 with its code only', () => {
    expect(sendRefusal({ status: 403, body: { code: 'messages.recipient_closed' } })).toBe('closed')
    expect(sendRefusal({ status: 403, body: { code: 'messages.recipient_blocked' } })).toBe('blocked')
    expect(sendRefusal({ status: 403, body: { code: 'messages.new_dialogs_limit' } })).toBe('newDialogs')
    expect(sendRefusal({ status: 403, body: { code: 'account.restricted' } })).toBeNull()
    expect(sendRefusal({ status: 404, body: { code: 'messages.recipient_closed' } })).toBeNull()
    expect(sendRefusal({ status: 0 })).toBeNull()
  })

  it('send again only while the answer is lost, then give the last answer', async () => {
    expect([0, 408, 429, 500, 502].every(retryableSend)).toBe(true)
    expect([200, 201, 400, 403, 404, 409].some(retryableSend)).toBe(false)
    const call = vi.fn(async (): Promise<DialogsOutcome> => ({ status: 503 }))
    const wait = vi.fn(async () => {})
    expect((await sendWithRetry(call, wait, [1, 2])).status).toBe(503)
    expect(call).toHaveBeenCalledTimes(3)
    expect(wait.mock.calls).toEqual([[1], [2]])
    const refused = vi.fn(async (): Promise<DialogsOutcome> => ({ status: 400 }))
    expect((await sendWithRetry(refused, wait)).status).toBe(400)
    expect(refused).toHaveBeenCalledTimes(1)
  })

  it('keep the counter of «Сообщения» live: a new or deleted message asks again, a read dialog gives the number', () => {
    const channel = fakeChannel()
    const changed = vi.fn()
    const read = vi.fn()
    const stop = followMessageChanges(channel, changed, read)
    channel.emit({ topic: `account:${me}`, type: 'messages.sent', data: message(1) })
    channel.emit({ topic: `account:${me}`, type: 'dialogs.read', data: { dialogId, unread: 2, dialogs: 1 } })
    channel.emit({ topic: 'post:0195f3a0-0000-7000-8000-000000000123', type: 'messages.sent', data: null })
    channel.reconnect()
    expect(changed).toHaveBeenCalledTimes(2)
    channel.emit({ topic: `account:${me}`, type: 'messages.deleted', data: { dialogId, id: message(1).id } })
    expect(changed).toHaveBeenCalledTimes(3)
    expect(read).toHaveBeenCalledWith(2)
    stop()
    channel.emit({ topic: `account:${me}`, type: 'messages.sent', data: message(1) })
    expect(changed).toHaveBeenCalledTimes(3)
  })
})
