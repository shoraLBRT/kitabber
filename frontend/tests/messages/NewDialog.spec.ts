// #610 (ADR-0219): writing to a person from their blog — the site's server finds the person and the dialog with them, and
// the screen without a dialog: nothing is made until a message is sent, the first one makes the dialog and gives the page
// its address, a lost answer is repeated with the same key, a refusal keeps the text, and a message the other person sends
// meanwhile brings their dialog.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import DialogScreen from '../../components/messages/DialogScreen.vue'
import {
  startDialog,
  type DialogApi,
  type DialogInfo,
  type DialogPeer,
  type DirectMessage,
} from '../../api/messages'
import type { ApiClient } from '../../api/client'
import type { RealtimeHandler } from '../../realtime/channel'
import { global } from '../shell/fixtures'

const dialogId = '0195f3a0-0000-7000-8000-00000000d001'
const me = '0195f3a0-0000-7000-8000-000000000001'
const peer: DialogPeer = {
  accountId: '0195f3a0-0000-7000-8000-000000000002',
  blogId: '0195f3a0-0000-7000-8000-0000000000b2',
  name: 'Борис',
  nickname: 'boris',
  avatarSources: [],
}
const info: DialogInfo = {
  id: dialogId,
  peerAccountId: peer.accountId,
  createdAt: '2026-12-08T10:00:00Z',
  lastMessageAt: '2026-12-08T10:00:00Z',
  peer,
  peerReadUpTo: null,
}

function message(n: number, text: string, sender = me, clientId: string | null = null): DirectMessage {
  return {
    id: `0195f3a0-0000-7000-8000-00000000e00${n}`,
    dialogId,
    senderAccountId: sender,
    text,
    sentAt: `2026-12-08T10:0${n}:00Z`,
    clientId,
    images: [],
    editedAt: null,
    editableUntil: '2026-12-09T10:00:00Z',
  }
}

/** An API that keeps the messages of the one dialog, as the real one does: by the sender's key, once. */
function keeping(kept: DirectMessage[] = []) {
  const keep: DialogApi['sendTo'] = async (_to, text, clientId) => {
    const known = kept.find((m) => m.clientId === clientId)
    if (known) return { status: 200, body: known }
    const made = message(kept.length + 1, text, me, clientId)
    kept.push(made)
    return { status: 201, body: made }
  }
  const api = {
    start: vi.fn<DialogApi['start']>(async () => ({
      status: 200,
      body: { peer, dialog: kept.length > 0 ? info : null },
    })),
    sendTo: vi.fn<DialogApi['sendTo']>(keep),
    send: vi.fn<DialogApi['send']>(keep),
    dialog: vi.fn<DialogApi['dialog']>(async () => ({ status: 200, body: info })),
    messages: vi.fn<DialogApi['messages']>(async () => ({
      status: 200,
      body: { items: [...kept].reverse(), nextCursor: null },
    })),
    markRead: vi.fn<DialogApi['markRead']>(async () => ({ status: 200, body: { unread: 0, dialogs: 0 } })),
    upload: vi.fn<DialogApi['upload']>(async () => ({ status: 'error' as const })),
    edit: vi.fn<DialogApi['edit']>(async () => ({ status: 0 })),
    remove: vi.fn<DialogApi['remove']>(async () => ({ status: 0 })),
  }
  return { api, kept, keep }
}

let wrapper: VueWrapper | undefined
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

async function mounted(api: DialogApi) {
  let key = 0
  let handler: RealtimeHandler = () => {}
  let reconnect = () => {}
  const opened = vi.fn()
  const w = mount(DialogScreen, {
    props: {
      api,
      blog: 'boris',
      newKey: () => `0195f3a0-0000-7000-8000-0000000c000${++key}`,
      wait: async () => {},
      channel: {
        on: (h: RealtimeHandler) => {
          handler = h
          return () => {}
        },
        onReconnect: (h: () => void) => {
          reconnect = h
          return () => {}
        },
      },
      onOpened: opened,
    },
    attachTo: document.body,
    global,
  })
  wrapper = w
  await flushPromises()
  const arrive = async (data: DirectMessage) => {
    handler({ topic: `account:${me}`, type: 'messages.sent', data })
    await flushPromises()
  }
  const write = async (text: string) => {
    await w.get('[data-testid="dialog-text"]').setValue(text)
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
  }
  return { w, opened, arrive, write, reconnect: () => reconnect() }
}

const texts = (w: VueWrapper) => w.findAll('[data-testid="dialog-message-text"]').map((item) => item.text())
const fieldText = (w: VueWrapper) =>
  (w.get('[data-testid="dialog-text"]').element as HTMLTextAreaElement).value

describe('a dialog that is not there yet', () => {
  it('shows the person and an empty dialog with the focus in the field, and makes nothing', async () => {
    const { api } = keeping()
    const { w, opened } = await mounted(api)
    expect(w.get('[data-testid="dialog-peer"]').text()).toBe('Борис')
    expect(w.find('[data-testid="dialog-empty"]').exists()).toBe(true)
    expect(w.get('[data-testid="dialog-back"]').attributes('href')).toBe('/u/boris')
    expect(document.activeElement).toBe(w.get('[data-testid="dialog-text"]').element)

    await w.get('[data-testid="dialog-text"]').setValue('Передумаю')
    w.unmount()
    await flushPromises()
    expect(api.sendTo).not.toHaveBeenCalled()
    expect(api.send).not.toHaveBeenCalled()
    expect(api.markRead).not.toHaveBeenCalled()
    expect(opened).not.toHaveBeenCalled()
  })

  it('is made by the first message; the next one goes to the dialog, and what is being typed stays', async () => {
    const { api, keep } = keeping()
    let answer = () => {}
    api.sendTo.mockImplementationOnce(async (...args) => {
      await new Promise<void>((resolve) => (answer = resolve))
      return keep(...args)
    })
    const { w, opened, write } = await mounted(api)
    await write('Здравствуйте!')
    await w.get('[data-testid="dialog-text"]').setValue('И ещё')
    answer()
    await flushPromises()

    expect(api.sendTo).toHaveBeenCalledWith(peer.accountId, 'Здравствуйте!', expect.any(String), [])
    expect(opened.mock.calls).toEqual([[dialogId]])
    expect(texts(w)).toEqual(['Здравствуйте!'])
    expect(fieldText(w)).toBe('И ещё')
    expect(w.get('[data-testid="dialog-back"]').attributes('href')).toBe('/messages')

    await write('И ещё')
    expect(api.send).toHaveBeenCalledWith(dialogId, 'И ещё', expect.any(String), [])
    expect(api.sendTo).toHaveBeenCalledTimes(1)
    expect(texts(w)).toEqual(['Здравствуйте!', 'И ещё'])
  })

  it('takes a picture with the first message', async () => {
    const { api } = keeping()
    const media = { id: '0195f3a0-0000-7000-8000-00000000f001', width: 4, height: 3, preview: null }
    api.upload.mockResolvedValue({ status: 'uploaded', media } as never)
    const { w, write } = await mounted(api)
    const input = w.get('[data-testid="dialog-attach-input"]')
    Object.defineProperty(input.element, 'files', {
      value: [new File(['x'], 'a.png', { type: 'image/png' })],
    })
    await input.trigger('change')
    await flushPromises()
    await write('')
    expect(api.sendTo).toHaveBeenCalledWith(peer.accountId, '', expect.any(String), [media.id])
  })

  it('repeats a send whose answer was lost with the same key: one message, one dialog', async () => {
    const { api, kept, keep } = keeping()
    api.sendTo.mockImplementationOnce(async (...args) => {
      await keep(...args)
      return { status: 502 }
    })
    const { w, opened, write } = await mounted(api)
    await write('Дошло?')
    expect(api.sendTo).toHaveBeenCalledTimes(2)
    expect(api.sendTo.mock.calls[0]).toEqual(api.sendTo.mock.calls[1])
    expect(kept).toHaveLength(1)
    expect(texts(w)).toEqual(['Дошло?'])
    expect(opened).toHaveBeenCalledTimes(1)
  })

  it('knows its dialog by the event of the own message when that is ahead of the answer', async () => {
    const { api } = keeping()
    api.sendTo.mockImplementation(() => new Promise(() => {}))
    const { w, opened, arrive, write } = await mounted(api)
    await write('Быстро')
    await arrive(message(1, 'Быстро', me, api.sendTo.mock.calls[0]![2]))
    expect(opened.mock.calls).toEqual([[dialogId]])
    expect(texts(w)).toEqual(['Быстро'])
  })

  it.each([
    ['messages.recipient_blocked', 'Пользователь ограничил вам отправку сообщений.', false],
    ['messages.recipient_closed', 'Пользователь не принимает личные сообщения.', false],
    [
      'messages.recipient_subscriptions_only',
      'Пользователь принимает сообщения только от тех, на кого подписан.',
      false,
    ],
    ['messages.new_dialogs_limit', 'Вы начали много новых диалогов за сутки. Попробуйте позже.', true],
    [
      'messages.repeated_text',
      'Вы уже отправили этот текст нескольким людям. Измените его или напишите позже.',
      true,
    ],
  ])('explains the refusal %s and keeps the text', async (code, says, toField) => {
    const { api } = keeping()
    api.sendTo.mockResolvedValue({ status: 403, body: { code } })
    const { w, opened, write } = await mounted(api)
    await write('Привет')
    expect(w.get('[data-testid="dialog-refused"]').text()).toBe(says)
    expect(fieldText(w)).toBe(toField ? 'Привет' : '')
    expect(texts(w)).toEqual(toField ? [] : ['Привет'])
    expect(api.sendTo).toHaveBeenCalledTimes(1)
    expect(opened).not.toHaveBeenCalled()
  })

  it('becomes the dialog the other person makes by writing first; a message of someone else changes nothing', async () => {
    const { api, kept } = keeping()
    const { w, opened, arrive } = await mounted(api)
    await w.get('[data-testid="dialog-text"]').setValue('Набираю')
    await arrive({ ...message(8, 'Чужое', '0195f3a0-0000-7000-8000-000000000009'), dialogId: 'other' })
    expect(opened).not.toHaveBeenCalled()

    kept.push(message(1, 'Я первый', peer.accountId))
    await arrive(kept[0]!)
    expect(opened.mock.calls).toEqual([[dialogId]])
    expect(texts(w)).toEqual(['Я первый'])
    expect(fieldText(w)).toBe('Набираю')
    expect(api.markRead).toHaveBeenCalledWith(dialogId)
  })

  it('finds after a break of the channel what was said meanwhile', async () => {
    const { api, kept } = keeping()
    const { w, opened, reconnect } = await mounted(api)
    kept.push(message(1, 'Пока вас не было', peer.accountId))
    reconnect()
    await flushPromises()
    expect(opened.mock.calls).toEqual([[dialogId]])
    expect(texts(w)).toEqual(['Пока вас не было'])
  })
})

it('opens the dialog that is there already', async () => {
  const { api } = keeping([message(1, 'Было', peer.accountId)])
  const { w, opened } = await mounted(api)
  expect(opened.mock.calls).toEqual([[dialogId]])
  expect(texts(w)).toEqual(['Было'])
  expect(api.markRead).toHaveBeenCalledWith(dialogId)
})

it('says when there is nobody to write to, and offers to try again after a failure', async () => {
  const { api } = keeping()
  api.start.mockResolvedValueOnce({ status: 404 })
  const missing = await mounted(api)
  expect(missing.w.get('[data-testid="dialog-missing"]').text()).toBe(
    'Написать некому: такого личного блога нет или это ваш блог.',
  )
  missing.w.unmount()

  api.start.mockResolvedValueOnce({ status: 502 })
  const failed = await mounted(api)
  await failed.w.get('[data-testid="dialog-error"] button').trigger('click')
  await flushPromises()
  expect(failed.w.find('[data-testid="dialog-empty"]').exists()).toBe(true)
})

describe('startDialog', () => {
  const profile = {
    id: peer.blogId,
    type: 'personal',
    accountId: peer.accountId,
    name: peer.name,
    nickname: peer.nickname,
    avatarSources: [],
    registeredAt: null,
  }

  function client(blog: object | null, dialog: { status: number; body?: unknown }) {
    const GET = vi.fn(async (path: string) =>
      path.startsWith('/api/v1/profiles')
        ? { data: blog ?? undefined, response: new Response(null, { status: blog ? 200 : 404 }) }
        : { data: dialog.body, response: new Response(null, { status: dialog.status }) },
    )
    return { api: { GET } as unknown as ApiClient, GET }
  }

  it('gives the dialog with the owner of the blog, or who they are without one', async () => {
    expect(await startDialog(client(profile, { status: 200, body: info }).api, 'boris')).toEqual({
      status: 200,
      body: { peer, dialog: info },
    })
    expect(await startDialog(client(profile, { status: 404 }).api, 'boris')).toEqual({
      status: 200,
      body: { peer, dialog: null },
    })
  })

  it('finds nobody on the own blog, on a topic and at a wrong address, without asking for a dialog', async () => {
    for (const blog of [
      { ...profile, registeredAt: '2026-01-01T00:00:00Z' },
      { ...profile, type: 'topic', accountId: null },
      null,
    ]) {
      const { api, GET } = client(blog, { status: 404 })
      expect((await startDialog(api, 'boris')).status).toBe(404)
      expect(GET).toHaveBeenCalledTimes(1)
    }
  })

  it('passes a failure on', async () => {
    expect((await startDialog(client(profile, { status: 401 }).api, 'boris')).status).toBe(401)
  })
})
