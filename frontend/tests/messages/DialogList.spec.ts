// E13-02 (#191, ADR-0202): the list of dialogs — loading, empty and failed states, the rows the latest activity first
// with the other person, the start of the last message («Вы: » before the person's own) and the unread number, the next
// page by the cursor — and the counter of «Сообщения» in the left menu. E13-07 (#215): the search by the other person.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import DialogList from '../../components/messages/DialogList.vue'
import ShellNav from '../../components/shell/ShellNav.vue'
import {
  appendDialogs,
  dialogsQuery,
  messageDeletedType,
  peerName,
  previewText,
  unreadMessagesOf,
  type DialogSummary,
  type DialogsApi,
  type DialogsOutcome,
} from '../../api/messages'
import type { RealtimeEvent } from '../../realtime/channel'
import { global } from '../shell/fixtures'

function dialog(n: number, name: string | null, unread: number, own = false): DialogSummary {
  const peer = `0195f3a0-0000-7000-8000-00000000d10${n}`
  return {
    id: `0195f3a0-0000-7000-8000-00000000d00${n}`,
    peer: { accountId: peer, blogId: null, name, nickname: name ? null : 'gleb', avatarSources: [] },
    lastMessage: {
      id: `0195f3a0-0000-7000-8000-00000000d20${n}`,
      senderAccountId: own ? '0195f3a0-0000-7000-8000-0000000000aa' : peer,
      text: `Сообщение ${n}`,
      sentAt: '2026-12-06T10:00:00Z',
      images: 0,
    },
    unread,
    lastMessageAt: '2026-12-06T10:00:00Z',
  }
}

const boris = dialog(1, 'Борис', 2)
const vera = dialog(2, 'Вера', 120)
const gleb = dialog(3, null, 0, true)

function fakeApi(overrides: Partial<DialogsApi> = {}): DialogsApi {
  return {
    load: vi.fn(async (cursor?: string | null) =>
      cursor === 'c1'
        ? { status: 200, body: { items: [vera, gleb], nextCursor: null } }
        : { status: 200, body: { items: [boris, vera], nextCursor: 'c1' } },
    ),
    unread: vi.fn(async () => ({ status: 200, body: { unread: 122, dialogs: 2 } })),
    ...overrides,
  }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

async function mounted(api: DialogsApi) {
  wrapper = mount(DialogList, { props: { api }, attachTo: document.body, global })
  await flushPromises()
  return wrapper
}

const rows = (w: VueWrapper) => w.findAll('[data-testid="dialog"]')

describe('DialogList', () => {
  it('shows five skeleton rows until the list is read, then the dialogs in the order the API gives', async () => {
    let finish: (outcome: DialogsOutcome) => void = () => {}
    const w = await mounted(fakeApi({ load: vi.fn(() => new Promise<DialogsOutcome>((r) => (finish = r))) }))
    expect(w.find('[data-testid="dialogs-loading"]').exists()).toBe(true)
    expect(w.findAll('.dialogs__skeleton')).toHaveLength(5)
    expect(w.get('[role="status"]').text()).toBe('Загрузка диалогов')

    finish({ status: 200, body: { items: [boris, gleb], nextCursor: null } })
    await flushPromises()
    expect(rows(w)).toHaveLength(2)
    expect(rows(w)[0]!.text()).toContain('Борис')
    expect(rows(w)[0]!.get('[data-testid="dialog-preview"]').text()).toBe('Сообщение 1')
    expect(rows(w)[0]!.get('[data-testid="dialog-unread"]').text()).toBe('2')
    expect(rows(w)[0]!.text()).toContain('2 непрочитанных')
    expect(rows(w)[0]!.classes()).toContain('dialogs__item--unread')
    expect(rows(w)[0]!.get('[data-testid="dialog-link"]').attributes('href')).toBe(`/messages/${boris.id}`)
    expect(rows(w)[1]!.text()).toContain('@gleb')
    expect(rows(w)[1]!.get('[data-testid="dialog-preview"]').text()).toBe('Вы: Сообщение 3')
    expect(rows(w)[1]!.find('[data-testid="dialog-unread"]').exists()).toBe(false)
    expect(w.find('[data-testid="dialogs-more"]').exists()).toBe(false)
  })

  it('reads the next page by the cursor and does not repeat a dialog that moved', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    expect(rows(w)[1]!.get('[data-testid="dialog-unread"]').text()).toBe('99+')
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    await flushPromises()
    expect(api.load).toHaveBeenLastCalledWith('c1', '')
    expect(rows(w).map((r) => r.attributes('data-unread'))).toEqual(['2', '120', '0'])
    expect(w.find('[data-testid="dialogs-more"]').exists()).toBe(false)
  })

  it('says when there are no dialogs yet', async () => {
    const w = await mounted(
      fakeApi({ load: vi.fn(async () => ({ status: 200, body: { items: [], nextCursor: null } })) }),
    )
    expect(w.get('[data-testid="dialogs-empty"]').text()).toContain('Диалогов пока нет')
  })

  it('offers «Повторить» when the list fails, and a failed next page keeps the rows shown', async () => {
    const load = vi.fn(async (): Promise<DialogsOutcome> => ({ status: 0 }))
    const w = await mounted(fakeApi({ load }))
    expect(w.get('[data-testid="dialogs-error"]').text()).toContain('Не удалось загрузить диалоги')
    load.mockResolvedValueOnce({ status: 200, body: { items: [boris], nextCursor: 'c1' } })
    await w.get('[data-testid="dialogs-error"] button').trigger('click')
    await flushPromises()
    expect(rows(w)).toHaveLength(1)
    load.mockResolvedValueOnce({ status: 502 })
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    await flushPromises()
    expect(rows(w)).toHaveLength(1)
    expect(w.get('[role="alert"]').text()).toBe('Не удалось загрузить следующие диалоги.')
    expect(w.get('[data-testid="dialogs-more"]').text()).toBe('Повторить')
  })
})

describe('the search of dialogs (E13-07)', () => {
  const field = (w: VueWrapper) => w.get<HTMLInputElement>('[data-testid="dialogs-search"]')
  const names = (w: VueWrapper) => w.findAll('.dialogs__name').map((n) => n.text())
  const found = (w: VueWrapper) => w.get('[data-testid="dialogs-found"]').text()
  const answer = (items: DialogSummary[], nextCursor: string | null = null): DialogsOutcome => ({
    status: 200,
    body: { items, nextCursor },
  })

  async function type(w: VueWrapper, text: string, pause = 300) {
    await field(w).setValue(text)
    await vi.advanceTimersByTimeAsync(pause)
  }

  beforeEach(() => {
    vi.useFakeTimers()
    vi.spyOn(window, 'scrollTo').mockImplementation(() => {})
  })
  afterEach(() => {
    vi.useRealTimers()
    vi.restoreAllMocks()
  })

  it('asks once, 300 ms after the last key, and says what is shown', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    expect(field(w).attributes()).toMatchObject({
      type: 'search',
      maxlength: '50',
      'aria-label': 'Поиск диалогов по собеседнику',
    })
    expect(found(w)).toBe('')
    vi.mocked(api.load).mockResolvedValue(answer([gleb], 'g1'))
    await type(w, 'г', 200)
    await type(w, ' гле ', 299)
    expect(api.load).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(api.load).toHaveBeenCalledTimes(2)
    expect(api.load).toHaveBeenLastCalledWith(null, 'гле')
    expect(names(w)).toEqual(['@gleb'])
    expect(found(w)).toBe('Показано диалогов по запросу: 1')

    // The same words with a space more are the same search; the next page keeps it.
    await type(w, 'гле  ')
    expect(api.load).toHaveBeenCalledTimes(2)
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    expect(api.load).toHaveBeenLastCalledWith('g1', 'гле')
  })

  it('shows the skeleton, then that nothing is found, and a failure with «Повторить» of the same search', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    let finish: (outcome: DialogsOutcome) => void = () => {}
    vi.mocked(api.load).mockReturnValueOnce(new Promise((r) => (finish = r)))
    await type(w, 'нет')
    expect(w.find('[data-testid="dialogs-loading"]').exists()).toBe(true)
    finish(answer([]))
    await flushPromises()
    expect(w.get('[data-testid="dialogs-empty"]').text()).toBe('По запросу «нет» диалогов нет.')
    expect(found(w)).toBe('По запросу «нет» диалогов нет.')

    vi.mocked(api.load)
      .mockResolvedValueOnce({ status: 502 })
      .mockResolvedValueOnce(answer([vera]))
    await type(w, 'вер')
    expect(field(w).element.value).toBe('вер')
    await w.get('[data-testid="dialogs-error"] button').trigger('click')
    await flushPromises()
    expect(api.load).toHaveBeenLastCalledWith(null, 'вер')
    expect(names(w)).toEqual(['Вера'])
  })

  it('drops an answer that a newer search, or the cleared field, overtook', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    const finish: Record<string, (outcome: DialogsOutcome) => void> = {}
    vi.mocked(api.load).mockImplementation((_, q = '') =>
      q ? new Promise((r) => (finish[q] = r)) : Promise.resolve(answer([boris, vera], 'c1')),
    )
    await type(w, 'бор')
    await type(w, 'гле')
    finish['гле']!(answer([gleb]))
    await flushPromises()
    finish['бор']!(answer([boris]))
    await flushPromises()
    expect(names(w)).toEqual(['@gleb'])

    await type(w, 'вер')
    await field(w).setValue('')
    await flushPromises()
    finish['вер']!(answer([vera]))
    await flushPromises()
    expect(names(w)).toEqual(['Борис', 'Вера'])
  })

  it('a next page of the whole list that comes after the search began is not added to the found rows', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    let finish: (outcome: DialogsOutcome) => void = () => {}
    vi.mocked(api.load)
      .mockReturnValueOnce(new Promise((r) => (finish = r)))
      .mockResolvedValueOnce(answer([boris], 'b1'))
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    await type(w, 'бор')
    finish(answer([vera, gleb]))
    await flushPromises()
    expect(names(w)).toEqual(['Борис'])
    expect(w.get('[data-testid="dialogs-more"]').text()).toBe('Показать ещё')
  })

  it('brings the whole list back at once when cleared, with its pages and scroll, and reads it again', async () => {
    const api = fakeApi()
    const w = await mounted(api)
    await w.get('[data-testid="dialogs-more"]').trigger('click')
    await flushPromises()
    const scroll = vi.spyOn(window, 'scrollY', 'get').mockReturnValue(40)
    vi.mocked(api.load).mockResolvedValueOnce(answer([gleb]))
    await type(w, 'гле')
    expect(names(w)).toEqual(['@gleb'])
    scroll.mockReturnValue(0)

    let finish: (outcome: DialogsOutcome) => void = () => {}
    vi.mocked(api.load).mockReturnValueOnce(new Promise((r) => (finish = r)))
    await field(w).setValue('')
    expect(names(w)).toEqual(['Борис', 'Вера', '@gleb'])
    expect(found(w)).toBe('')
    expect(window.scrollTo).toHaveBeenCalledWith(0, 40)
    // A message came to Глеб's dialog meanwhile: the quiet reading brings it and its unread number.
    expect(api.load).toHaveBeenLastCalledWith(null, '')
    finish(answer([{ ...gleb, unread: 1 }, boris, vera]))
    await flushPromises()
    expect(rows(w).map((r) => r.attributes('data-unread'))).toEqual(['1', '2', '120'])
  })

  it('keeps the search when a message is deleted meanwhile, and does not show the old rows again', async () => {
    let tell: (event: RealtimeEvent) => void = () => {}
    const channel = {
      on: (listener: (event: RealtimeEvent) => void) => {
        tell = listener
        return () => {}
      },
      onReconnect: () => () => {},
    }
    const api = fakeApi()
    wrapper = mount(DialogList, { props: { api, channel }, attachTo: document.body, global })
    await flushPromises()
    const w = wrapper
    vi.mocked(api.load).mockResolvedValue(answer([boris]))
    await type(w, 'бор')
    const left = { ...boris, lastMessage: { ...boris.lastMessage!, text: 'Осталось' } }
    vi.mocked(api.load).mockResolvedValue(answer([left]))
    tell({ topic: 'account:1', type: messageDeletedType, data: {} } as RealtimeEvent)
    await flushPromises()
    expect(api.load).toHaveBeenLastCalledWith(null, 'бор')
    expect(w.get('[data-testid="dialog-preview"]').text()).toBe('Осталось')

    vi.mocked(api.load).mockReturnValueOnce(new Promise(() => {}))
    await field(w).setValue('')
    expect(w.find('[data-testid="dialogs-loading"]').exists()).toBe(true)
    expect(w.text()).not.toContain('Сообщение 1')
  })

  it('the query of a page leaves the empty values out', () => {
    expect(dialogsQuery()).toEqual({})
    expect(dialogsQuery('c1', '  ')).toEqual({ cursor: 'c1' })
    expect(dialogsQuery(null, ' Вера ')).toEqual({ q: 'Вера' })
  })
})

describe('dialog helpers', () => {
  it('name the peer, mark the own last message and keep each dialog once', () => {
    expect(peerName(boris)).toBe('Борис')
    expect(peerName({ peer: { ...gleb.peer, nickname: null } })).toBe('Пользователь')
    expect(previewText({ ...boris, lastMessage: null })).toBe('Сообщений нет')
    const photo = (images: number, text = '') => ({ ...boris.lastMessage!, images, text })
    expect(previewText({ ...boris, lastMessage: photo(1) })).toBe('Фото')
    expect(previewText({ ...boris, lastMessage: photo(3) })).toBe('3 фото')
    expect(previewText({ ...boris, lastMessage: photo(1, 'Смотри') })).toBe('Смотри')
    expect(previewText({ ...boris, lastMessage: { ...photo(1), senderAccountId: 'me' } })).toBe('Вы: Фото')
    expect(appendDialogs([boris], [boris, vera]).map((d) => d.id)).toEqual([boris.id, vera.id])
    expect(unreadMessagesOf({ status: 200, body: { unread: 3, dialogs: 2 } })).toBe(3)
    expect(unreadMessagesOf({ status: 401 })).toBeNull()
  })
})

describe('ShellNav counter', () => {
  it('shows the unread messages on «Сообщения», «99+» above 99, and nothing at zero', () => {
    const nav = mount(ShellNav, { props: { currentPath: '/', counts: { messages: 3 } }, global })
    const messages = nav.get('[data-nav="messages"]')
    expect(messages.get('[data-testid="nav-badge"]').text()).toBe('3')
    expect(messages.text()).toContain('непрочитанных: 3')
    expect(nav.findAll('[data-testid="nav-badge"]')).toHaveLength(1)
    nav.unmount()
    const many = mount(ShellNav, { props: { currentPath: '/', counts: { messages: 120 } }, global })
    expect(many.get('[data-testid="nav-badge"]').text()).toBe('99+')
    many.unmount()
    const none = mount(ShellNav, { props: { currentPath: '/' }, global })
    expect(none.findAll('[data-testid="nav-badge"]')).toHaveLength(0)
    none.unmount()
  })
})
