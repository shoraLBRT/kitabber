// E13-04 (#205, ADR-0215): pictures in the dialog — picked ones are uploaded at once with «Загружаем…», a reason when
// refused and «Убрать фото», at most four; a message of pictures alone goes out, is shown from the picked file, and is
// sent again with the same key and pictures; a picture opens the viewer from the site's own address, and one that can
// no longer be shown says so.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import DialogScreen from '../../components/messages/DialogScreen.vue'
import MessageImages from '../../components/messages/MessageImages.vue'
import type { ChatImage, DialogApi, DialogsOutcome, DirectMessage } from '../../api/messages'
import type { MediaUpload } from '../../api/media'
import { global } from '../shell/fixtures'

const dialogId = '0195f3a0-0000-7000-8000-00000000d001'
const peer = '0195f3a0-0000-7000-8000-00000000d101'
const imageId = (n: number) => `0195f3a0-0000-7000-8000-00000000f00${n}`

const image = (n: number, patch: Partial<ChatImage> = {}): ChatImage => ({
  id: imageId(n),
  width: 800,
  height: 600,
  available: true,
  preview: null,
  ...patch,
})

function uploaded(n: number): MediaUpload {
  return {
    status: 'uploaded',
    media: {
      id: imageId(n),
      kind: 'image',
      contentType: 'image/webp',
      size: 10,
      fileName: null,
      createdAt: '2026-12-08T10:00:00Z',
      preview: null,
      width: 800,
      height: 600,
    },
  }
}

function fakeApi(overrides: Partial<DialogApi> = {}): DialogApi {
  const peerView = { accountId: peer, blogId: null, name: 'Борис', nickname: 'boris', avatarSources: [] }
  let next = 0
  return {
    start: vi.fn(async () => ({ status: 0 })),
    sendTo: vi.fn(async () => ({ status: 0 })),
    dialog: vi.fn(async () => ({
      status: 200,
      body: { id: dialogId, peerAccountId: peer, createdAt: '', lastMessageAt: '', peer: peerView },
    })),
    messages: vi.fn(async () => ({ status: 200, body: { items: [], nextCursor: null } })),
    send: vi.fn(async (_id: string, text: string, clientId: string, images: string[]) => ({
      status: 201,
      body: {
        id: 'm1',
        dialogId,
        senderAccountId: 'me',
        text,
        sentAt: '2026-12-08T10:00:00Z',
        clientId,
        images: images.map((id) => ({ ...image(1), id })),
        editedAt: null,
        editableUntil: '2026-12-09T10:00:00Z',
      } satisfies DirectMessage,
    })),
    markRead: vi.fn(async () => ({ status: 200, body: { unread: 0, dialogs: 0 } })),
    upload: vi.fn(async () => uploaded(++next)),
    edit: vi.fn(async () => ({ status: 0 })),
    remove: vi.fn(async () => ({ status: 0 })),
    ...overrides,
  }
}

let wrapper: VueWrapper | undefined
const revoked = vi.fn()

beforeEach(() => {
  let n = 0
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: vi.fn(() => `blob:p${++n}`), revokeObjectURL: revoked }),
  )
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.unstubAllGlobals()
  revoked.mockClear()
})

async function screen(api: DialogApi) {
  wrapper = mount(DialogScreen, {
    props: { api, dialogId, newKey: () => 'key-1', wait: async () => {} },
    attachTo: document.body,
    global,
  })
  await flushPromises()
  return wrapper
}

async function pick(w: VueWrapper, count = 1) {
  const input = w.get('[data-testid="dialog-attach-input"]')
  const files = Array.from({ length: count }, (_, i) => new File(['x'], `${i}.png`, { type: 'image/png' }))
  Object.defineProperty(input.element, 'files', { value: files, configurable: true })
  Object.defineProperty(input.element, 'value', { value: '', writable: true, configurable: true })
  await input.trigger('change')
}

const drafts = (w: VueWrapper) => w.findAll('[data-testid="dialog-attachment"]')
const send = (w: VueWrapper) => w.get('[data-testid="dialog-send"]')

describe('pictures in the composer', () => {
  it('uploads a picked picture and sends it without text, shown from the file meanwhile', async () => {
    let finish: (upload: MediaUpload) => void = () => {}
    let answer: (outcome: DialogsOutcome) => void = () => {}
    const api = fakeApi({ upload: vi.fn(() => new Promise<MediaUpload>((r) => (finish = r))) })
    const kept = api.send
    api.send = vi.fn(() => new Promise<DialogsOutcome>((r) => (answer = r)))
    const w = await screen(api)
    expect(send(w).attributes('disabled')).toBeDefined()

    await pick(w)
    expect(drafts(w)[0]!.get('[role="status"]').text()).toBe('Загружаем…')
    // A text does not go before its picture is there.
    await w.get('[data-testid="dialog-text"]').setValue('Смотри')
    expect(send(w).attributes('disabled')).toBeDefined()
    await w.get('[data-testid="dialog-text"]').setValue('')
    finish(uploaded(1))
    await flushPromises()
    expect(drafts(w)[0]!.attributes('data-state')).toBe('ready')

    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    expect(api.send).toHaveBeenCalledWith(dialogId, '', 'key-1', [imageId(1)])
    expect(drafts(w)).toHaveLength(0)
    const message = w.get('[data-testid="dialog-message"]')
    expect(message.attributes('data-state')).toBe('sending')
    expect(message.find('[data-testid="dialog-message-text"]').exists()).toBe(false)
    expect(message.get('[data-testid="message-image"]').attributes('src')).toBe('blob:p1')

    answer(await kept(dialogId, '', 'key-1', [imageId(1)]))
    await flushPromises()
    expect(w.findAll('[data-testid="dialog-message"]')).toHaveLength(1)
    expect(w.get('[data-testid="message-image"]').attributes('src')).toBe(
      `/bff/dialogs/${dialogId}/images/${imageId(1)}`,
    )
    w.unmount()
    wrapper = undefined
    expect(revoked).toHaveBeenCalledWith('blob:p1')
  })

  it('takes at most four, says why one was refused, and removes one with the focus kept', async () => {
    const api = fakeApi()
    vi.mocked(api.upload).mockResolvedValueOnce({ status: 'unsupported' })
    const w = await screen(api)
    await pick(w, 6)
    await flushPromises()
    expect(api.upload).toHaveBeenCalledTimes(4)
    expect(w.get('[data-testid="dialog-attach"]').attributes('disabled')).toBeDefined()
    expect(drafts(w)[0]!.attributes('data-state')).toBe('error')
    expect(drafts(w)[0]!.get('[role="alert"]').text()).not.toBe('')

    const remove = drafts(w)[0]!.get<HTMLButtonElement>('button')
    expect(remove.attributes('aria-label')).toBe('Убрать фото 1')
    remove.element.focus()
    await remove.trigger('click')
    await flushPromises()
    expect(drafts(w)).toHaveLength(3)
    expect(document.activeElement).toBe(w.get('[data-testid="dialog-attach"]').element)
  })

  it('sends the same pictures with the same key again after a lost answer', async () => {
    const api = fakeApi()
    vi.mocked(api.send).mockResolvedValueOnce({ status: 0 })
    const w = await screen(api)
    await pick(w, 2)
    await flushPromises()
    await w.get('[data-testid="dialog-composer"]').trigger('submit')
    await flushPromises()
    const call = [dialogId, '', 'key-1', [imageId(1), imageId(2)]]
    expect(vi.mocked(api.send).mock.calls).toEqual([call, call])
    expect(w.findAll('[data-testid="dialog-message"]')).toHaveLength(1)
  })
})

describe('MessageImages', () => {
  const shown = (images: ChatImage[]) =>
    (wrapper = mount(MessageImages, { props: { dialogId, images }, attachTo: document.body, global }))

  it('holds the place of a picture by its size and opens the viewer at it', async () => {
    const w = shown([image(1, { available: false }), image(2), image(3)])
    const open = w.findAll('[data-testid="message-image-open"]')
    expect(open.map((b) => b.attributes('aria-label'))).toEqual([
      'Открыть на весь экран: Фото 2 из 3',
      'Открыть на весь экран: Фото 3 из 3',
    ])
    expect(w.findAll('[data-testid="message-image"]')[0]!.attributes()).toMatchObject({
      width: '800',
      height: '600',
    })
    expect(w.get('[data-testid="message-image-missing"]').text()).toBe('Фото недоступно')

    await open[1]!.trigger('click')
    await flushPromises()
    const viewer = document.querySelector('[role="dialog"]')!
    expect(viewer.querySelector('img')!.getAttribute('src')).toBe(
      `/bff/dialogs/${dialogId}/images/${imageId(3)}`,
    )
  })

  it('says when a picture did not load', async () => {
    const w = shown([image(1)])
    await w.get('[data-testid="message-image"]').trigger('error')
    expect(w.get('[data-testid="message-image"]').attributes('data-state')).toBe('error')
  })
})
