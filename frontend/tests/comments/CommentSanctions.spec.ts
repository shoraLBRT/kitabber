import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CommentSanctions from '../../components/comments/CommentSanctions.vue'
import CommentTree from '../../components/comments/CommentTree.vue'
import {
  commentModerationActionOf,
  loadCommentSanctions,
  moderateComment,
  noCommentSanctions,
  type CommentSanction,
} from '../../api/comment-moderation'
import { actionText, isAppealable, notificationLink, type Notification } from '../../api/notifications'
import type { ApiClient } from '../../api/client'
import { useToast } from '../../composables/useToast'
import { commentMenuItems } from '../../utils/comment-menu'
import { comment } from './factory'

// A moderator's sanctions of comments (E15-04b, FR-MOD, ADR-0225): the items of the comment's menu and what they ask
// for, the list of what may be given back, the calls the site's server makes and the actions it takes, and the author's
// notifications. The dialog of the reason is in tests/topic/TopicRemoveDialog.spec.ts, the page against the fake API in
// e2e/comment-sanctions.spec.ts; the server's rules in CommentSanctionApiTests.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }, teleport: true }
const id = '0195f3a0-0000-7000-8000-0000000000e1'
const sanction: CommentSanction = {
  id: '0195f3a0-0000-7000-8000-0000000000f1',
  commentId: id,
  postId: 'p1',
  kind: 'comment_deletion',
  reason: 'spam',
  reasonTitle: 'Спам и обман',
  note: 'Реклама',
  appliedAt: '2026-12-08T10:00:00Z',
  authorAccountId: 'a2',
  text: 'Купите здесь',
}

let wrapper: ReturnType<typeof mount> | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  useToast().clear()
})

describe('the moderator’s items of a comment’s menu', () => {
  const ids = (...args: Parameters<typeof commentMenuItems>) => commentMenuItems(...args).map((i) => i.id)

  it('stand on someone else’s comment, «Скрыть ветку» only over replies, and on no own or deleted one', () => {
    const alone = comment('1', null, 1, 0, 'a2')
    const replied = comment('1', null, 1, 2, 'a2')
    expect(ids(alone, false, 0, false, false, null, false, true)).toEqual(['moderate-delete'])
    expect(ids(replied, false, 0, false, false, null, false, true)).toEqual([
      'moderate-delete',
      'moderate-hide',
    ])
    expect(ids(replied, false, 0, false, false, null, false, false)).toEqual([])
    expect(ids(replied, true, 0, false, false, null, false, true)).not.toContain('moderate-delete')
    expect(ids({ ...replied, deleted: true }, false, 0, false, false, null, false, true)).toEqual([])
  })

  it('ask the page for the sanction chosen', async () => {
    wrapper = mount(CommentTree, {
      props: {
        postId: 'p1',
        signedIn: true,
        state: {
          status: 'found',
          comments: [comment('1', null, 1, 1, 'a2'), comment('1.1', '1', 2, 0, 'a3')],
          maxDepth: 8,
        },
        authors: new Map(),
        branches: {},
        moderator: true,
      },
      slots: { moderation: '<p data-testid="slot">список</p>' },
      attachTo: document.body,
      global: { stubs },
    })
    expect(wrapper.find('[data-testid="slot"]').exists()).toBe(true)
    for (const label of ['Удалить как модератор', 'Скрыть ветку']) {
      await wrapper.get('button[aria-label="Меню комментария"]').trigger('click')
      const item = wrapper.findAll('[role="menuitem"]').find((found) => found.text() === label)
      await item!.trigger('click')
      await flushPromises()
    }
    expect(wrapper.emitted('moderate')).toEqual([
      ['1', 'comment_deletion'],
      ['1', 'comment_thread_hiding'],
    ])
  })
})

describe('CommentSanctions', () => {
  it('shows what was hidden with its reason and gives it back', async () => {
    const lift = vi.fn().mockResolvedValueOnce(false).mockResolvedValueOnce(true)
    const bare = { ...sanction, id: 'f2', kind: 'comment_thread_hiding', note: null, text: '' }
    wrapper = mount(CommentSanctions, { props: { sanctions: [sanction, bare], lift } })
    expect(wrapper.get('summary').text()).toBe('Скрыто модерацией · 2')
    const [first, second] = wrapper.findAll('[data-testid="comment-sanction"]')
    expect(first!.text()).toContain('Купите здесь')
    expect(first!.text()).toContain('Комментарий удалён модератором')
    expect(first!.text()).toContain('Причина: Спам и обман. Реклама')
    expect(second!.text()).toContain('Комментарий без текста')
    expect(second!.text()).toContain('Ветка скрыта модератором')

    await first!.get('button').trigger('click')
    await flushPromises()
    expect(useToast().toasts.map((toast) => toast.message)).toEqual([
      'Не удалось отменить решение. Попробуйте ещё раз.',
    ])
    await first!.get('button').trigger('click')
    await flushPromises()
    expect(lift).toHaveBeenCalledTimes(2)
    expect(lift).toHaveBeenCalledWith(sanction)
    expect(useToast().toasts.at(-1)!.message).toBe('Решение отменено')
  })

  it('is not there when nothing is hidden', () => {
    wrapper = mount(CommentSanctions, { props: { sanctions: [], lift: vi.fn() } })
    expect(wrapper.find('details').exists()).toBe(false)
  })
})

describe('the calls of the site’s server', () => {
  it('take only an action on a comment', () => {
    const put = { action: 'put', id, kind: 'comment_deletion', reason: 'spam', note: ' слова ' }
    expect(commentModerationActionOf(put)).toEqual({ ...put, note: 'слова' })
    expect(commentModerationActionOf({ action: 'lift', id, kind: 'comment_thread_hiding' })).toEqual({
      action: 'lift',
      id,
      kind: 'comment_thread_hiding',
    })
    for (const wrong of [
      null,
      { ...put, id: '../posts' },
      { ...put, kind: 'deletion' },
      { ...put, reason: '' },
      { ...put, action: 'purge' },
    ])
      expect(commentModerationActionOf(wrong)).toBeNull()
  })

  it('put and lift the sanction of that kind, and read nothing as not allowed', async () => {
    const POST = vi.fn(async () => ({ response: { status: 201 } }))
    const DELETE = vi.fn(async () => ({ response: { status: 204 } }))
    const GET = vi.fn(async () => ({ response: { status: 500 } }))
    const client = { POST, DELETE, GET } as unknown as ApiClient
    const path = { params: { path: { commentId: id } } }
    const address = '/api/v1/moderation/comments/{commentId}/sanctions'
    expect(
      await moderateComment(client, {
        action: 'put',
        id,
        kind: 'comment_deletion',
        reason: 'spam',
        note: null,
      }),
    ).toBe(201)
    expect(POST).toHaveBeenCalledWith(`${address}/comment_deletion`, {
      ...path,
      body: { reason: 'spam', note: null },
    })
    expect(await moderateComment(client, { action: 'lift', id, kind: 'comment_thread_hiding' })).toBe(204)
    expect(DELETE).toHaveBeenCalledWith(`${address}/comment_thread_hiding`, path)
    expect(await loadCommentSanctions(client, 'p1')).toEqual(noCommentSanctions)
  })
})

describe('the author’s notifications', () => {
  it('say what happened to the comment and lead to the post, or to the comment that came back', () => {
    const put = {
      type: 'moderation_sanction',
      postId: 'p1',
      commentId: id,
      moderation: { sanction: 'comment_deletion', reason: 'Спам и обман' },
      actor: {},
    } as unknown as Notification
    expect(actionText(put)).toBe('удалила ваш комментарий')
    expect(notificationLink(put)).toBe('/u/-/p1')
    expect(isAppealable(put)).toBe(true)
    const lifted = {
      ...put,
      type: 'moderation_sanction_lifted',
      moderation: { sanction: 'comment_thread_hiding' },
    } as unknown as Notification
    expect(actionText(lifted)).toBe('вернула ваш комментарий вместе с ответами')
    expect(notificationLink(lifted)).toBe(`/u/-/p1#comment-${id}`)
    expect(notificationLink({ ...lifted, type: 'moderation_appeal_overturned' })).toBe(
      `/u/-/p1#comment-${id}`,
    )
  })
})
