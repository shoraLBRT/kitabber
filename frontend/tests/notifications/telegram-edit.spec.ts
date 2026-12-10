// E19-11 (#237, ADR-0254): an edit of a channel's post offered to its author — the row is from «Telegram», says that
// the author's text is kept, and leads to the post. E19-11b (#674): its buttons — «Показать правку канала» with the
// channel's text, «Применить» and «Оставить свой текст», the row leaving the list once answered or gone, and the
// refusals (the antispam's 422, the conflict's 409) kept under the buttons.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import NotificationList from '../../components/notifications/NotificationList.vue'
import TelegramEditActions from '../../components/notifications/TelegramEditActions.vue'
import {
  actionText,
  actorName,
  notificationLink,
  type Notification,
  type NotificationsApi,
} from '../../api/notifications'
import {
  channelText,
  editError,
  ownTelegramEdits,
  type EditOutcome,
  type TelegramEditsApi,
} from '../../api/telegram-edits'
import { useToast } from '../../composables/useToast'
import { NuxtLink } from '../shell/fixtures'

const toast = useToast()
const post = '0195f3a0-0000-7000-8000-00000000e237'

const edit: Notification = {
  id: 'e1',
  type: 'telegram_post_edit',
  actor: { accountId: 'a1', blogId: 'b1', name: 'Анна', nickname: 'anna', avatarSources: [] },
  postId: post,
  commentId: null,
  reactionKind: null,
  blogId: 'b1',
  createdAt: '2026-12-10T10:00:00Z',
  read: false,
  group: 'e1',
  actorCount: 1,
}

const reply: Notification = { ...edit, id: 'n2', group: 'n2', type: 'comment_reply' }

const offered = {
  title: 'Черенки смородины',
  body: {
    version: 1,
    blocks: [
      { id: 'p1', type: 'paragraph', data: { text: 'Черенкуем в <b>августе</b>.' } },
      { id: 'l1', type: 'list', data: { style: 'unordered', items: ['секатор', 'вода'] } },
    ],
  },
  offeredAt: '2026-12-10T10:00:00Z',
}

function feed(items: Notification[]): NotificationsApi {
  return {
    load: vi.fn(async () => ({ status: 200, body: { items, nextCursor: null } })),
    unread: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
    markRead: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
    markAllRead: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
  }
}

function edits(
  result: EditOutcome,
  loaded: EditOutcome = { status: 200, body: offered },
): TelegramEditsApi & { load: ReturnType<typeof vi.fn>; answer: ReturnType<typeof vi.fn> } {
  return { load: vi.fn(async () => loaded), answer: vi.fn(async () => result) }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  toast.clear()
})

async function list(api: TelegramEditsApi, items: Notification[] = [edit, reply]) {
  wrapper = mount(NotificationList, {
    props: { api: feed(items), edits: api },
    attachTo: document.body,
    global: { components: { NuxtLink } },
  })
  await flushPromises()
  return wrapper
}

async function actions(api: TelegramEditsApi) {
  wrapper = mount(TelegramEditActions, { props: { postId: post, api }, attachTo: document.body })
  await flushPromises()
  return wrapper
}

const rows = (w: VueWrapper) => w.findAll('[data-testid="notification"]')

describe('an offered edit of a channel post', () => {
  it('comes from Telegram and leads to the post', () => {
    expect(actorName(edit)).toBe('Telegram')
    expect(actionText(edit)).toContain('пост изменён в канале')
    expect(notificationLink(edit)).toBe(`/u/-/${post}`)
  })

  it('has its three buttons; another row has none', async () => {
    const w = await list(edits({ status: 204 }))

    const group = rows(w)[0]!.get('[data-testid="telegram-edit"]')
    expect(group.attributes('role')).toBe('group')
    expect(group.attributes('aria-label')).toBe('Правка поста в канале')
    expect(group.get('[data-testid="telegram-edit-show"]').text()).toBe('Показать правку канала')
    expect(group.get('[data-testid="telegram-edit-apply"]').text()).toBe('Применить')
    expect(group.get('[data-testid="telegram-edit-keep"]').text()).toBe('Оставить свой текст')
    expect(rows(w)[1]!.find('[data-testid="telegram-edit"]').exists()).toBe(false)
  })

  it('«Показать правку канала» reads the channel’s text once and folds it away again', async () => {
    const api = edits({ status: 204 })
    const w = await actions(api)
    const show = w.get('[data-testid="telegram-edit-show"]')
    expect(show.attributes('aria-expanded')).toBe('false')

    await show.trigger('click')
    await flushPromises()

    expect(api.load).toHaveBeenCalledWith(post)
    const text = w.get('[data-testid="telegram-edit-text"]')
    expect(text.text()).toContain('Текст в канале')
    expect(text.text()).toContain('Черенки смородины')
    expect(text.text()).toContain('Черенкуем в августе.')
    expect(text.text()).toContain('секатор')
    expect(show.attributes('aria-expanded')).toBe('true')
    expect(show.attributes('aria-controls')).toBe(text.attributes('id'))
    expect(show.text()).toBe('Скрыть правку канала')

    await show.trigger('click')
    expect(w.find('[data-testid="telegram-edit-text"]').exists()).toBe(false)
    await show.trigger('click')
    expect(w.find('[data-testid="telegram-edit-text"]').exists()).toBe(true)
    expect(api.load).toHaveBeenCalledTimes(1)
  })

  it('«Применить» applies the edit and the row leaves the list', async () => {
    const api = edits({ status: 204 })
    const w = await list(api)

    await rows(w)[0]!.get('[data-testid="telegram-edit-apply"]').trigger('click')
    await flushPromises()

    expect(api.answer).toHaveBeenCalledTimes(1)
    expect(api.answer).toHaveBeenCalledWith(post, 'apply')
    expect(rows(w)).toHaveLength(1)
    expect(rows(w)[0]!.text()).toContain('ответил на ваш комментарий')
    expect(toast.toasts.map((i) => i.message)).toEqual(['Правка канала применена'])
  })

  it('«Оставить свой текст» dismisses the edit and the row leaves the list', async () => {
    const api = edits({ status: 204 })
    const w = await list(api)

    await rows(w)[0]!.get('[data-testid="telegram-edit-keep"]').trigger('click')
    await flushPromises()

    expect(api.answer).toHaveBeenCalledWith(post, 'keep')
    expect(rows(w)).toHaveLength(1)
    expect(toast.toasts.map((i) => i.message)).toEqual(['Ваш текст оставлен'])
  })

  it('an offer no longer there leaves the list with a word why', async () => {
    const gone = { status: 404, body: { code: 'telegram_edit_not_found' } }
    const w = await list(edits(gone, gone))

    await rows(w)[0]!.get('[data-testid="telegram-edit-show"]').trigger('click')
    await flushPromises()

    expect(rows(w)).toHaveLength(1)
    expect(toast.toasts.map((i) => i.message)).toEqual([
      'Правка уже неактуальна: на неё ответили или пост удалён',
    ])
  })

  it('the antispam’s refusal stays under the buttons and the row stays', async () => {
    const w = await actions(
      edits({ status: 422, body: { code: 'moderation.spam_rejected', detail: 'Пост похож на рекламу.' } }),
    )

    await w.get('[data-testid="telegram-edit-apply"]').trigger('click')
    await flushPromises()

    expect(w.get('[data-testid="telegram-edit-error"]').text()).toBe('Пост похож на рекламу.')
    expect(w.find('[role="alert"]').exists()).toBe(true)
    expect(w.emitted('answered')).toBeUndefined()
  })

  it('a conflict stays under the buttons', async () => {
    const w = await actions(edits({ status: 409, body: { code: 'posts.revision_conflict' } }))

    await w.get('[data-testid="telegram-edit-apply"]').trigger('click')
    await flushPromises()

    expect(w.get('[data-testid="telegram-edit-error"]').text()).toBe(
      'Пост изменился, пока вы решали: откройте его и попробуйте снова',
    )
    expect(w.emitted('answered')).toBeUndefined()
  })

  it('a second press while answering sends nothing more', async () => {
    let finish: (outcome: EditOutcome) => void = () => {}
    const api = {
      load: vi.fn(async () => ({ status: 200, body: offered })),
      answer: vi.fn(() => new Promise<EditOutcome>((resolve) => (finish = resolve))),
    }
    const w = await actions(api)

    await w.get('[data-testid="telegram-edit-apply"]').trigger('click')
    await w.get('[data-testid="telegram-edit-keep"]').trigger('click')
    await w.get('[data-testid="telegram-edit-show"]').trigger('click')
    finish({ status: 204 })
    await flushPromises()

    expect(api.answer).toHaveBeenCalledTimes(1)
    expect(api.load).not.toHaveBeenCalled()
    expect(w.emitted('answered')).toEqual([['apply']])
  })
})

describe('editError', () => {
  it('names each refusal', () => {
    expect(editError({ status: 401 })).toBe('Сессия закончилась. Войдите снова.')
    expect(editError({ status: 403, body: { code: 'email_not_confirmed' } })).toBe(
      'Подтвердите почту, чтобы править посты',
    )
    expect(editError({ status: 403, body: { code: 'account.restricted' } })).toBe(
      'Аккаунт ограничен: править посты сейчас нельзя',
    )
    expect(
      editError({ status: 422, body: { code: 'moderation.duplicate', detail: 'Такой пост уже был.' } }),
    ).toBe('Такой пост уже был.')
    expect(editError({ status: 0 })).toBe('Не получилось, попробуйте ещё раз')
  })
})

describe('channelText', () => {
  it('is the title, then the text of the blocks; a version with no text is empty', () => {
    expect(channelText(offered as never)).toBe('Черенки смородины\n\nЧеренкуем в августе.\n\nсекатор\n\nвода')
    expect(channelText({ title: null, body: { blocks: [] }, offeredAt: '' } as never)).toBe('')
  })
})

describe('ownTelegramEdits', () => {
  it('reads, applies and dismisses the offer', async () => {
    const response = (status: number) => ({
      data: undefined,
      error: undefined,
      response: new Response(null, { status }),
    })
    const client = {
      GET: vi.fn(async () => response(200)),
      POST: vi.fn(async () => response(204)),
      DELETE: vi.fn(async () => response(204)),
    }
    const api = ownTelegramEdits(client as never)
    const options = { params: { path: { id: post } } }

    expect((await api.load(post)).status).toBe(200)
    expect(client.GET).toHaveBeenCalledWith('/api/v1/posts/{id}/telegram-edit', options)
    expect((await api.answer(post, 'apply')).status).toBe(204)
    expect(client.POST).toHaveBeenCalledWith('/api/v1/posts/{id}/telegram-edit/apply', options)
    expect((await api.answer(post, 'keep')).status).toBe(204)
    expect(client.DELETE).toHaveBeenCalledWith('/api/v1/posts/{id}/telegram-edit', options)
  })
})
