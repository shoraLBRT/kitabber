// E19-10 (#227, ADR-0243): a proposal of a channel's post in the notification feed — the row from «Telegram» leading
// to the editor with the draft, «Опубликовать» in one request, «Править» with the draft's blocks, «Пропустить», the row
// leaving the list once answered or gone, and the refusals kept under the buttons.
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import NotificationList from '../../components/notifications/NotificationList.vue'
import TelegramProposalActions from '../../components/notifications/TelegramProposalActions.vue'
import {
  actionText,
  actorName,
  notificationLink,
  type Notification,
  type NotificationsApi,
} from '../../api/notifications'
import {
  ownTelegramProposals,
  proposalError,
  type ProposalOutcome,
  type TelegramProposalsApi,
} from '../../api/telegram-proposals'
import { useToast } from '../../composables/useToast'
import { NuxtLink } from '../shell/fixtures'

const toast = useToast()
const draft = '0195f3a0-0000-7000-8000-00000000d227'

const proposal: Notification = {
  id: 'p1',
  type: 'telegram_post_proposal',
  actor: { accountId: 'a1', blogId: 'b1', name: 'Анна', nickname: 'anna', avatarSources: [] },
  postId: draft,
  commentId: null,
  reactionKind: null,
  blogId: 'b1',
  createdAt: '2026-12-10T10:00:00Z',
  read: false,
  group: 'p1',
  actorCount: 1,
}

const reply: Notification = { ...proposal, id: 'n2', group: 'n2', type: 'comment_reply' }

function feed(items: Notification[]): NotificationsApi {
  return {
    load: vi.fn(async () => ({ status: 200, body: { items, nextCursor: null } })),
    unread: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
    markRead: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
    markAllRead: vi.fn(async () => ({ status: 200, body: { unread: 0 } })),
  }
}

function proposals(result: ProposalOutcome): TelegramProposalsApi & { answer: ReturnType<typeof vi.fn> } {
  return { answer: vi.fn(async () => result) }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  toast.clear()
})

async function list(api: TelegramProposalsApi, items: Notification[] = [proposal, reply]) {
  wrapper = mount(NotificationList, {
    props: { api: feed(items), proposals: api },
    attachTo: document.body,
    global: { components: { NuxtLink } },
  })
  await flushPromises()
  return wrapper
}

async function actions(api: TelegramProposalsApi) {
  wrapper = mount(TelegramProposalActions, {
    props: { postId: draft, api },
    attachTo: document.body,
    global: { components: { NuxtLink } },
  })
  await flushPromises()
  return wrapper
}

const rows = (w: VueWrapper) => w.findAll('[data-testid="notification"]')

describe('the row of a proposal', () => {
  it('is from «Telegram», tells of the new post and leads to the editor with the draft', () => {
    expect(actorName(proposal)).toBe('Telegram')
    expect(actionText(proposal)).toBe('в вашем канале новый пост: опубликовать его здесь?')
    expect(notificationLink(proposal)).toBe(`/write?draft=${draft}`)
  })

  it('has the three buttons; another row has none', async () => {
    const w = await list(proposals({ status: 200 }))

    expect(rows(w)[0]!.text()).toContain('Telegram в вашем канале новый пост')
    const group = rows(w)[0]!.get('[data-testid="telegram-proposal"]')
    expect(group.attributes('role')).toBe('group')
    expect(group.attributes('aria-label')).toBe('Новый пост канала')
    expect(group.get('[data-testid="telegram-proposal-publish"]').text()).toBe('Опубликовать')
    expect(group.get('[data-testid="telegram-proposal-edit"]').text()).toBe('Править')
    expect(group.get('[data-testid="telegram-proposal-skip"]').text()).toBe('Пропустить')
    expect(rows(w)[1]!.find('[data-testid="telegram-proposal"]').exists()).toBe(false)
  })

  it('«Опубликовать» publishes in one request and the row leaves the list', async () => {
    const api = proposals({ status: 200, body: { id: draft, status: 'published' } })
    const w = await list(api)

    await rows(w)[0]!.get('[data-testid="telegram-proposal-publish"]').trigger('click')
    await flushPromises()

    expect(api.answer).toHaveBeenCalledTimes(1)
    expect(api.answer).toHaveBeenCalledWith(draft, 'publish')
    expect(rows(w)).toHaveLength(1)
    expect(rows(w)[0]!.text()).toContain('ответил на ваш комментарий')
    expect(toast.toasts.map((i) => i.message)).toEqual(['Пост опубликован'])
  })

  it('«Пропустить» deletes the draft and the row leaves the list', async () => {
    const api = proposals({ status: 204 })
    const w = await list(api)

    await rows(w)[0]!.get('[data-testid="telegram-proposal-skip"]').trigger('click')
    await flushPromises()

    expect(api.answer).toHaveBeenCalledWith(draft, 'skip')
    expect(rows(w)).toHaveLength(1)
    expect(toast.toasts.map((i) => i.message)).toEqual(['Пост пропущен, он не вернётся'])
  })

  it('«Править» opens the editor with the draft', async () => {
    const w = await actions(proposals({ status: 200 }))

    const edit = w.get('[data-testid="telegram-proposal-edit"]')
    expect(edit.attributes('href')).toBe(`/write?draft=${draft}`)
    await edit.trigger('click')
    expect(w.emitted('open')).toHaveLength(1)
  })

  it('a proposal no longer there leaves the list with a word why', async () => {
    const w = await list(proposals({ status: 404, body: { code: 'posts.post_not_found' } }))

    await rows(w)[0]!.get('[data-testid="telegram-proposal-publish"]').trigger('click')
    await flushPromises()

    expect(rows(w)).toHaveLength(1)
    expect(toast.toasts.map((i) => i.message)).toEqual([
      'Предложение уже неактуально: пост опубликован или удалён',
    ])
  })

  it('a refusal stays under the buttons and the row stays', async () => {
    const w = await actions(
      proposals({
        status: 422,
        body: { code: 'moderation.spam_rejected', detail: 'Пост похож на рекламу.' },
      }),
    )

    await w.get('[data-testid="telegram-proposal-publish"]').trigger('click')
    await flushPromises()

    expect(w.get('[data-testid="telegram-proposal-error"]').text()).toBe('Пост похож на рекламу.')
    expect(w.find('[role="alert"]').exists()).toBe(true)
    expect(w.emitted('answered')).toBeUndefined()
  })

  it('a second press while answering sends nothing more', async () => {
    let finish: (outcome: ProposalOutcome) => void = () => {}
    const api = { answer: vi.fn(() => new Promise<ProposalOutcome>((resolve) => (finish = resolve))) }
    const w = await actions(api)

    await w.get('[data-testid="telegram-proposal-publish"]').trigger('click')
    await w.get('[data-testid="telegram-proposal-skip"]').trigger('click')
    finish({ status: 200 })
    await flushPromises()

    expect(api.answer).toHaveBeenCalledTimes(1)
    expect(w.emitted('answered')).toEqual([['publish']])
  })
})

describe('proposalError', () => {
  it('names each refusal', () => {
    expect(proposalError({ status: 401 })).toBe('Сессия закончилась. Войдите снова.')
    expect(proposalError({ status: 400, body: { code: 'validation' } })).toBe(
      'Пост не проходит проверки публикации, поправьте его в редакторе',
    )
    expect(proposalError({ status: 403, body: { code: 'email_not_confirmed' } })).toBe(
      'Подтвердите почту, чтобы публиковать посты',
    )
    expect(proposalError({ status: 403, body: { code: 'account.restricted' } })).toBe(
      'Аккаунт ограничен: публиковать посты сейчас нельзя',
    )
    expect(proposalError({ status: 409, body: { code: 'posts.held_by_moderation' } })).toBe(
      'Модератор снял пост, опубликовать его можно после решения',
    )
    expect(proposalError({ status: 0 })).toBe('Не получилось, попробуйте ещё раз')
  })
})

describe('ownTelegramProposals', () => {
  it('publishes the draft or deletes it', async () => {
    const response = (status: number) => ({
      data: undefined,
      error: undefined,
      response: new Response(null, { status }),
    })
    const client = {
      POST: vi.fn(async () => response(200)),
      DELETE: vi.fn(async () => response(204)),
    }
    const api = ownTelegramProposals(client as never)

    expect((await api.answer(draft, 'publish')).status).toBe(200)
    expect(client.POST).toHaveBeenCalledWith('/api/v1/posts/{id}/publish', {
      params: { path: { id: draft } },
    })
    expect((await api.answer(draft, 'skip')).status).toBe(204)
    expect(client.DELETE).toHaveBeenCalledWith('/api/v1/posts/{id}', { params: { path: { id: draft } } })
  })
})
