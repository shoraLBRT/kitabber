// E13-05 (#206, ADR-0216): the «…» of a message and its long press on a phone — copying any text, changing and deleting the
// own message, with the focus kept and the refusals said; a change and a deletion from the channel, in whatever order the
// answers come; what happened while the page was offline; and the list of dialogs, which shows neither an old nor a deleted text.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import DialogList from '../../components/messages/DialogList.vue'
import DialogScreen from '../../components/messages/DialogScreen.vue'
import {
  mergeMessages,
  previewText,
  type DialogApi,
  type DialogsOutcome,
  type DialogSummary,
  type DirectMessage,
} from '../../api/messages'
import { useToast } from '../../composables/useToast'
import { messageMenuItems } from '../../utils/message-menu'
import type { RealtimeHandler } from '../../realtime/channel'
import { global } from '../shell/fixtures'

const dialogId = '0195f3a0-0000-7000-8000-00000000d001'
const peer = '0195f3a0-0000-7000-8000-00000000d101'
const me = '0195f3a0-0000-7000-8000-000000000001'
const now = new Date('2026-12-08T12:00:00Z')

function message(n: number, sender = me, extra: Partial<DirectMessage> = {}): DirectMessage {
  return {
    id: `0195f3a0-0000-7000-8000-00000000e00${n}`,
    dialogId,
    senderAccountId: sender,
    text: `Сообщение ${n}`,
    sentAt: `2026-12-08T10:0${n}:00Z`,
    clientId: null,
    images: [],
    editedAt: null,
    editableUntil: '2100-01-01T00:00:00Z',
    ...extra,
  }
}

const picture = { id: 'p1', width: 4, height: 3, available: true, preview: null }
const page = (...items: DirectMessage[]): DialogsOutcome => ({
  status: 200,
  body: { items, nextCursor: null },
})

function fakeApi(overrides: Partial<DialogApi> = {}): DialogApi {
  return {
    start: vi.fn(async () => ({ status: 0 })),
    sendTo: vi.fn(async () => ({ status: 0 })),
    dialog: vi.fn(async () => ({
      status: 200,
      body: {
        id: dialogId,
        peerAccountId: peer,
        createdAt: '',
        lastMessageAt: '',
        peer: { accountId: peer, blogId: null, name: 'Борис', nickname: 'boris', avatarSources: [] },
      },
    })),
    messages: vi.fn(async () => page(message(3), message(2, peer), message(1))),
    send: vi.fn(async () => ({ status: 0 })),
    markRead: vi.fn(async () => ({ status: 200, body: { unread: 0, dialogs: 0 } })),
    upload: vi.fn(async () => ({ status: 'error' as const })),
    edit: vi.fn(async (_id: string, id: string, text: string) => ({
      status: 200,
      body: { ...message(Number(id.at(-1))), text, editedAt: '2026-12-08T12:00:00Z' },
    })),
    remove: vi.fn(async () => ({ status: 204 })),
    ...overrides,
  }
}

function fakeChannel() {
  const handlers = new Set<RealtimeHandler>()
  const reconnects = new Set<() => void>()
  return {
    on: (handler: RealtimeHandler) => {
      handlers.add(handler)
      return () => handlers.delete(handler)
    },
    onReconnect: (handler: () => void) => {
      reconnects.add(handler)
      return () => reconnects.delete(handler)
    },
    async emit(type: string, data: unknown) {
      for (const handler of handlers) handler({ topic: `account:${me}`, type, data })
      await flushPromises()
    },
    async reconnect() {
      for (const handler of reconnects) handler()
      await flushPromises()
    },
  }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  useToast().clear()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

async function mounted(api: DialogApi, extra: Record<string, unknown> = {}) {
  wrapper = mount(DialogScreen, {
    props: { api, dialogId, wait: async () => {}, ...extra },
    attachTo: document.body,
    global,
  })
  await flushPromises()
  return wrapper
}

function onPhone() {
  vi.spyOn(window, 'matchMedia').mockImplementation(
    (query: string) =>
      ({ matches: true, media: query, addEventListener() {}, removeEventListener() {} }) as never,
  )
}

const texts = (w: VueWrapper) => w.findAll('[data-testid="dialog-message-text"]').map((p) => p.text())
const item = (w: VueWrapper, n: number) => w.get(`[data-id="${message(n).id}"]`)
const toasts = () => useToast().toasts.map((toast) => toast.message)
const labels = (selector: string) =>
  [...document.querySelectorAll(selector)].map((el) => el.textContent?.trim())
const trigger = (w: VueWrapper, n: number) => item(w, n).get('.message-menu button')

async function choose(w: VueWrapper, n: number, action: string) {
  await trigger(w, n).trigger('click')
  await flushPromises()
  document.querySelector<HTMLElement>(`[data-id="${action}"]`)!.click()
  await flushPromises()
}

async function confirmDelete() {
  document.querySelector<HTMLElement>('[data-testid="message-delete-confirm"]')!.click()
  await flushPromises()
}

describe('the menu of a message', () => {
  it('copies any text, and changes or deletes only the own kept message, the change within its time', () => {
    const ids = (m: Parameters<typeof messageMenuItems>[0], own: boolean, at = now.getTime()) =>
      messageMenuItems(m, own, at).map((i) => i.id)
    expect(ids(message(1), true)).toEqual(['copy', 'edit', 'delete'])
    expect(ids(message(1), true, Date.parse(message(1).editableUntil))).toEqual(['copy', 'delete'])
    expect(ids(message(1, peer), false)).toEqual(['copy'])
    expect(ids(message(1, me, { text: '', images: [picture] }), true)).toEqual(['edit', 'delete'])
    expect(ids(message(1, peer, { text: '', images: [picture] }), false)).toEqual([])
    expect(ids({ ...message(1), state: 'failed' }, true)).toEqual(['copy'])
  })

  it('opens from its labelled button and copies the text of the other person', async () => {
    const writeText = vi.fn(async () => {})
    vi.stubGlobal('navigator', { ...navigator, clipboard: { writeText } })
    const w = await mounted(fakeApi())
    expect(trigger(w, 2).attributes('aria-label')).toContain('Действия с сообщением от')
    await trigger(w, 2).trigger('click')
    expect(labels('[role="menuitem"]')).toEqual(['Скопировать текст'])
    await w.get('[data-id="copy"]').trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith('Сообщение 2')
    expect(toasts()).toEqual(['Текст скопирован'])
  })

  it('copies the older way when the clipboard refuses, and says when that fails too', async () => {
    vi.stubGlobal('navigator', {
      ...navigator,
      clipboard: { writeText: () => Promise.reject(new Error('no')) },
    })
    let copied = ''
    const command = vi.fn(() => {
      copied = (document.activeElement as HTMLTextAreaElement).value
      return true
    })
    Object.defineProperty(document, 'execCommand', { value: command, configurable: true })
    const w = await mounted(fakeApi())
    await choose(w, 2, 'copy')
    expect(copied).toBe('Сообщение 2')
    expect(document.activeElement).toBe(trigger(w, 2).element)
    command.mockReturnValue(false)
    await choose(w, 2, 'copy')
    expect(toasts()).toEqual(['Текст скопирован', 'Не удалось скопировать текст'])
    expect(document.querySelectorAll('body > textarea')).toHaveLength(0)
  })

  it('is a sheet on a phone, opened by the button or by a long press that is not a scroll', async () => {
    onPhone()
    const w = await mounted(fakeApi())
    await trigger(w, 1).trigger('click')
    expect(labels('[data-testid="message-menu-sheet"] button')).toEqual([
      'Скопировать текст',
      'Редактировать',
      'Удалить',
    ])
    document.querySelector<HTMLElement>('[data-testid="dialog-backdrop"]')!.click()
    await flushPromises()
    expect(document.querySelector('[data-testid="message-menu-sheet"]')).toBeNull()

    vi.useFakeTimers()
    const finger = { pointerType: 'touch', clientX: 10, clientY: 10 }
    await item(w, 1).trigger('pointerdown', finger)
    await item(w, 1).trigger('pointermove', { ...finger, clientY: 60 })
    await vi.advanceTimersByTimeAsync(600)
    expect(document.querySelector('[data-testid="message-menu-sheet"]')).toBeNull()

    await item(w, 1).trigger('pointerdown', { ...finger, pointerType: 'mouse' })
    await vi.advanceTimersByTimeAsync(600)
    expect(document.querySelector('[data-testid="message-menu-sheet"]')).toBeNull()

    await item(w, 1).trigger('pointerdown', finger)
    await vi.advanceTimersByTimeAsync(600)
    const sheet = () => document.querySelector('[data-testid="message-menu-sheet"]')
    expect(sheet()).not.toBeNull()
    // The click of the lifted finger presses nothing; a later one does.
    const backdrop = document.querySelector<HTMLElement>('[data-testid="dialog-backdrop"]')!
    await item(w, 1).trigger('pointerup', finger)
    backdrop.click()
    await flushPromises()
    expect(sheet()).not.toBeNull()
    await vi.advanceTimersByTimeAsync(150)
    backdrop.click()
    await flushPromises()
    expect(sheet()).toBeNull()
  })
})

describe('changing a message', () => {
  it('opens the text in place, saves by Enter, marks it edited and gives the focus back', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    await choose(w, 1, 'edit')
    const field = w.get<HTMLTextAreaElement>('[data-testid="message-edit-text"]')
    expect(field.element.value).toBe('Сообщение 1')
    expect(document.activeElement).toBe(field.element)

    await field.setValue('  Исправлено ')
    await field.trigger('keydown', { key: 'Enter', shiftKey: true })
    expect(api.edit).not.toHaveBeenCalled()
    await field.trigger('keydown', { key: 'Enter' })
    await flushPromises()
    expect(api.edit).toHaveBeenCalledWith(dialogId, message(1).id, 'Исправлено')
    expect(texts(w)).toEqual(['Исправлено', 'Сообщение 2', 'Сообщение 3'])
    expect(item(w, 1).get('[data-testid="dialog-message-edited"]').text()).toBe('· изменено')
    expect(item(w, 2).find('[data-testid="dialog-message-edited"]').exists()).toBe(false)
    expect(document.activeElement).toBe(trigger(w, 1).element)
  })

  it('is left by Escape, «Отмена» or an unchanged text without a call', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    const leave = [
      () => w.get('[data-testid="message-edit-text"]').trigger('keydown', { key: 'Escape' }),
      () => w.get('[data-testid="message-edit-cancel"]').trigger('click'),
      () => w.get('[data-testid="message-edit"]').trigger('submit'),
    ]
    for (const close of leave) {
      await choose(w, 1, 'edit')
      await close()
      await flushPromises()
      expect(w.find('[data-testid="message-edit"]').exists()).toBe(false)
      expect(document.activeElement).toBe(trigger(w, 1).element)
    }
    expect(api.edit).not.toHaveBeenCalled()
    expect(texts(w)[0]).toBe('Сообщение 1')
  })

  it('takes no empty or too long text, but lets the caption of a picture go', async () => {
    const captioned = message(1, me, { images: [picture] })
    const api = fakeApi({ messages: vi.fn(async () => page(message(3), captioned)) })
    const w = await mounted(api)
    await choose(w, 3, 'edit')
    const field = w.get('[data-testid="message-edit-text"]')
    for (const bad of ['  ', 'а'.repeat(4001)]) {
      await field.setValue(bad)
      await field.trigger('keydown', { key: 'Enter' })
      expect(w.get('[data-testid="message-edit-save"]').attributes('disabled')).toBeDefined()
    }
    expect(w.get('[data-testid="message-edit-error"]').text()).toContain('Сообщение длиннее')
    expect(api.edit).not.toHaveBeenCalled()

    await choose(w, 1, 'edit')
    await w.get('[data-testid="message-edit-text"]').setValue('')
    await w.get('[data-testid="message-edit"]').trigger('submit')
    expect(api.edit).toHaveBeenCalledWith(dialogId, captioned.id, '')
  })

  it('keeps the written text under the reason when the server does not take it', async () => {
    const reasons: [DialogsOutcome, string][] = [
      [{ status: 403, body: { code: 'messages.edit_closed' } }, 'Время на правку вышло'],
      [{ status: 403, body: { code: 'messages.recipient_blocked' } }, 'ограничил вам отправку'],
      [{ status: 0 }, 'Не удалось сохранить правку'],
    ]
    let answer: DialogsOutcome = { status: 0 }
    const w = await mounted(fakeApi({ edit: vi.fn(async () => answer) }))
    await choose(w, 1, 'edit')
    const field = w.get<HTMLTextAreaElement>('[data-testid="message-edit-text"]')
    for (const [outcome, reason] of reasons) {
      answer = outcome
      await field.setValue('Новое')
      await w.get('[data-testid="message-edit"]').trigger('submit')
      await flushPromises()
      expect(w.get('[data-testid="message-edit-error"]').text()).toContain(reason)
      expect(field.element.value).toBe('Новое')
    }
    // Deleted in another tab meanwhile: there is nothing left to change.
    answer = { status: 404, body: { code: 'messages.message_not_found' } }
    await w.get('[data-testid="message-edit"]').trigger('submit')
    await flushPromises()
    expect(texts(w)).toEqual(['Сообщение 2', 'Сообщение 3'])
    expect(toasts()).toEqual(['Это сообщение уже удалено'])
  })
})

describe('deleting a message', () => {
  it('asks first; «Отмена» keeps it, «Удалить» takes it away and moves the focus to the next one', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    await choose(w, 1, 'delete')
    const window = document.querySelector('[role="dialog"]')!
    expect(window.textContent).toContain('Сообщение пропадёт у вас и у собеседника')
    expect(document.activeElement?.textContent?.trim()).toBe('Отмена')
    ;(document.activeElement as HTMLElement).click()
    await flushPromises()
    expect(api.remove).not.toHaveBeenCalled()
    expect(document.activeElement).toBe(trigger(w, 1).element)

    await choose(w, 1, 'delete')
    await confirmDelete()
    expect(api.remove).toHaveBeenCalledWith(dialogId, message(1).id)
    expect(texts(w)).toEqual(['Сообщение 2', 'Сообщение 3'])
    expect(document.querySelector('[role="dialog"]')).toBeNull()
    expect(toasts()).toEqual(['Сообщение удалено'])
    expect(document.activeElement).toBe(trigger(w, 2).element)
  })

  it('keeps the message and the question when it fails; one already gone counts as deleted', async () => {
    let answer: DialogsOutcome = { status: 0 }
    const only = vi.fn(async () => page(message(1)))
    const w = await mounted(fakeApi({ messages: only, remove: vi.fn(async () => answer) }))
    await choose(w, 1, 'delete')
    await confirmDelete()
    expect(texts(w)).toEqual(['Сообщение 1'])
    expect(toasts()).toEqual(['Не удалось удалить сообщение. Попробуйте ещё раз.'])

    answer = { status: 404, body: { code: 'messages.message_not_found' } }
    await confirmDelete()
    expect(w.find('[data-testid="dialog-empty"]').exists()).toBe(true)
    expect(document.activeElement).toBe(w.get('[data-testid="dialog-text"]').element)
  })
})

describe('what the other side or another tab did', () => {
  it('shows a change and takes a deleted message away without touching the focus', async () => {
    const channel = fakeChannel()
    const w = await mounted(fakeApi(), { channel })
    await channel.emit('messages.edited', {
      ...message(2, peer),
      text: 'Иначе',
      editedAt: '2026-12-08T12:00:01Z',
    })
    expect(texts(w)).toEqual(['Сообщение 1', 'Иначе', 'Сообщение 3'])
    expect(item(w, 2).find('[data-testid="dialog-message-edited"]').exists()).toBe(true)

    await channel.emit('messages.deleted', { dialogId: 'another', id: message(1).id })
    await channel.emit('messages.deleted', { dialogId, id: message(2).id })
    expect(texts(w)).toEqual(['Сообщение 1', 'Сообщение 3'])
    expect(document.activeElement).toBe(document.body)
    // A late answer does not bring it back.
    await channel.emit('messages.sent', message(2, peer))
    expect(texts(w)).toEqual(['Сообщение 1', 'Сообщение 3'])
  })

  it('keeps the version changed last whatever order the events and the pages come in', async () => {
    const channel = fakeChannel()
    let older: (outcome: DialogsOutcome) => void = () => {}
    const messages = vi.fn((_id: string, cursor?: string | null) =>
      cursor
        ? new Promise<DialogsOutcome>((resolve) => (older = resolve))
        : Promise.resolve({ status: 200, body: { items: [message(3)], nextCursor: 'c1' } }),
    )
    const w = await mounted(fakeApi({ messages }), { channel })
    await channel.emit('messages.edited', { ...message(3), text: 'Позже', editedAt: '2026-12-08T12:00:02Z' })
    await channel.emit('messages.edited', { ...message(3), text: 'Раньше', editedAt: '2026-12-08T12:00:01Z' })
    expect(texts(w)).toEqual(['Позже'])

    // The earlier page was read before the change and the deletion, and comes after them.
    await w.get('[data-testid="dialog-older"]').trigger('click')
    await channel.emit('messages.edited', { ...message(1), text: 'Новое', editedAt: '2026-12-08T12:00:03Z' })
    await channel.emit('messages.deleted', { dialogId, id: message(2).id })
    expect(texts(w)).toEqual(['Позже'])
    older(page(message(2), message(1)))
    await flushPromises()
    expect(texts(w)).toEqual(['Новое', 'Позже'])
    expect(mergeMessages([{ ...message(1), text: 'Б', editedAt: 'b' }], [message(1)])[0]!.text).toBe('Б')
  })

  it('learns after a break what was changed and deleted on every page shown', async () => {
    const channel = fakeChannel()
    let offline = false
    const messages = vi.fn(async (_id: string, cursor?: string | null): Promise<DialogsOutcome> => {
      if (!offline)
        return cursor
          ? page(message(2, peer), message(1))
          : { status: 200, body: { items: [message(4), message(3)], nextCursor: 'c1' } }
      return cursor
        ? page({ ...message(1), text: 'Первое иначе', editedAt: '2026-12-08T12:00:01Z' })
        : { status: 200, body: { items: [message(5, peer), message(3)], nextCursor: 'c2' } }
    })
    const w = await mounted(fakeApi({ messages }), { channel })
    await w.get('[data-testid="dialog-older"]').trigger('click')
    await flushPromises()
    expect(texts(w)).toHaveLength(4)

    offline = true
    await channel.reconnect()
    expect(texts(w)).toEqual(['Первое иначе', 'Сообщение 3', 'Сообщение 5'])

    // A failed reading says nothing of what was deleted.
    messages.mockResolvedValue({ status: 502 })
    await channel.reconnect()
    expect(texts(w)).toHaveLength(3)
  })

  it('drops a message being sent again when it was deleted meanwhile', async () => {
    const send = vi.fn(async (): Promise<DialogsOutcome> => ({
      status: 410,
      body: { code: 'messages.deleted' },
    }))
    const w = await mounted(fakeApi({ send }))
    await w.get('[data-testid="dialog-text"]').setValue('Дошло и удалено')
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    expect(send).toHaveBeenCalledTimes(1)
    expect(texts(w)).toEqual(['Сообщение 1', 'Сообщение 2', 'Сообщение 3'])
  })
})

describe('the list of dialogs', () => {
  const row = (n: number, text: string | null): DialogSummary => ({
    id: `d${n}`,
    peer: { accountId: peer, blogId: null, name: `Борис ${n}`, nickname: null, avatarSources: [] },
    lastMessage: text
      ? { id: `m${n}`, senderAccountId: peer, text, sentAt: message(1).sentAt, images: 0 }
      : null,
    unread: 0,
    lastMessageAt: message(1).sentAt,
  })

  it('reads again the rows shown when a message is changed or deleted, and keeps them when that fails', async () => {
    const channel = fakeChannel()
    let second: string | null = 'Тайна'
    const load = vi.fn(async (cursor?: string | null): Promise<DialogsOutcome> =>
      cursor
        ? { status: 200, body: { items: [row(2, second)], nextCursor: null } }
        : { status: 200, body: { items: [row(1, 'Привет')], nextCursor: 'c1' } },
    )
    const w = mount(DialogList, {
      props: { api: { load, unread: vi.fn() }, channel },
      attachTo: document.body,
      global,
    })
    wrapper = w
    await flushPromises()
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    await flushPromises()
    const previews = () => w.findAll('[data-testid="dialog-preview"]').map((p) => p.text())
    expect(previews()).toEqual(['Привет', 'Тайна'])

    second = 'Не тайна'
    await channel.emit('messages.edited', {})
    expect(previews()).toEqual(['Привет', 'Не тайна'])
    second = null
    await channel.emit('messages.deleted', {})
    expect(previews()).toEqual(['Привет', 'Сообщений нет'])
    expect(previewText(row(2, null))).toBe('Сообщений нет')

    load.mockResolvedValue({ status: 502 })
    await channel.reconnect()
    expect(previews()).toEqual(['Привет', 'Сообщений нет'])
  })
})
