import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import { deleteCommentThread, withoutThread, type Comment, type CommentsState } from '../../api/comments'
import { actionText, notificationLink } from '../../api/notifications'
import type { ApiClient } from '../../api/client'
import { useToast } from '../../composables/useToast'
import { commentMenuItems } from '../../utils/comment-menu'
import { comment } from './factory'

// Deleting a thread (E09-13, docs/ui/comments.md, ADR-0184): the post author's «Удалить ветку» in a comment's menu, its
// confirmation, the thread gone from the page, the call of the API and the notification's row. The page against the
// fake API is in e2e/comment-thread.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }, teleport: true }
const now = Date.parse('2026-11-20T12:05:00Z')
const ids = (comments: readonly Comment[]) => comments.map((c) => c.id)

let wrapper: ReturnType<typeof mount>

function mountTree(comments: Comment[], removeThread: (id: string) => Promise<boolean>) {
  const state: CommentsState = { status: 'found', comments, maxDepth: 8 }
  wrapper = mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: true,
      state,
      authors: new Map(),
      branches: {},
      postAuthor: true,
      removeThread,
    },
    attachTo: document.body,
    global: { stubs },
  })
  return wrapper
}

afterEach(() => {
  wrapper?.unmount()
  useToast().clear()
})

describe('commentMenuItems: delete a thread', () => {
  it('offers the post author «Удалить ветку» last on someone else’s comment and on an own one with replies', () => {
    const foreign = comment('1', null, 1, 0, 'a2')
    expect(commentMenuItems(foreign, false, now, true, false, null, true).map((i) => i.id)).toEqual([
      'pin',
      'block',
      'delete-thread',
    ])
    const reply = comment('1.1', '1', 2, 2)
    expect(commentMenuItems(reply, true, now, false, false, null, true).map((i) => i.id)).toEqual([
      'edit',
      'delete',
      'delete-thread',
    ])
    // The own comment without replies: «Удалить» is enough.
    expect(
      commentMenuItems(comment('1.1', '1', 2), true, now, false, false, null, true).map((i) => i.id),
    ).toEqual(['edit', 'delete'])
    expect(commentMenuItems(foreign, false, now, false, false, null, false)).toEqual([])
  })
})

describe('withoutThread', () => {
  const tree = [
    comment('1', null, 1, 4),
    comment('1.1', '1', 2, 2),
    comment('1.1.1', '1.1', 3, 1),
    comment('1.1.1.1', '1.1.1', 4),
    comment('1.2', '1', 2),
    comment('2', null, 1),
  ]

  it('drops the comment with its replies and counts them off above', () => {
    const rest = withoutThread(tree, '1.1')
    expect(ids(rest)).toEqual(['1', '1.2', '2'])
    expect(rest[0]!.replies).toBe(1)
    expect(ids(withoutThread(tree, '1'))).toEqual(['2'])
    expect(withoutThread(tree, 'missing')).toEqual(tree)
  })

  it('drops a stub above left with no replies and keeps one that still holds some', () => {
    const stubbed = tree.map((c) => (c.id === '1' || c.id === '1.1' ? { ...c, deleted: true } : c))
    expect(ids(withoutThread(stubbed, '1.1.1'))).toEqual(['1', '1.2', '2'])
    expect(ids(withoutThread(withoutThread(stubbed, '1.2'), '1.1.1'))).toEqual(['2'])
  })
})

describe('deleteCommentThread', () => {
  it('deletes with DELETE /comments/{id}/thread, giving the status; 0 when offline', async () => {
    const calls: unknown[] = []
    const api = {
      DELETE: async (path: string, init: unknown) => {
        calls.push([path, init])
        return { response: { status: 204 } }
      },
    } as unknown as ApiClient
    expect(await deleteCommentThread(api, '1')).toBe(204)
    expect(calls).toEqual([['/api/v1/comments/{id}/thread', { params: { path: { id: '1' } } }]])
    const thrown = {
      DELETE: async () => {
        throw new Error('offline')
      },
    } as unknown as ApiClient
    expect(await deleteCommentThread(thrown, '1')).toBe(0)
  })
})

describe('CommentTree: «Удалить ветку»', () => {
  it('asks first, deletes on confirmation and says so; a failure keeps the dialog open and is told', async () => {
    const removeThread = vi.fn(async () => false)
    mountTree([comment('1', null, 1, 0, 'a2')], removeThread)
    await flushPromises()
    await wrapper.get('[data-comment-id="1"] button[aria-label="Меню комментария"]').trigger('click')
    await flushPromises()
    await wrapper.get('[data-id="delete-thread"]').trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('Удалить ветку?')
    expect(removeThread).not.toHaveBeenCalled()

    const confirm = () =>
      (document.querySelector('[data-testid="comment-thread-delete-confirm"]') as HTMLElement).click()
    confirm()
    await flushPromises()
    expect(removeThread).toHaveBeenCalledWith('1')
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Не удалось удалить ветку')
    expect(document.querySelector('[data-testid="comment-thread-delete-confirm"]')).not.toBeNull()

    removeThread.mockResolvedValueOnce(true)
    confirm()
    await flushPromises()
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Ветка удалена')
  })
})

describe('the notification of a deleted thread', () => {
  it('names what happened and leads to the post', () => {
    expect(actionText({ type: 'comment_thread_deleted' })).toBe(
      'удалил ветку с вашим комментарием под своим постом',
    )
    expect(
      notificationLink({
        type: 'comment_thread_deleted',
        postId: 'p1',
        commentId: null,
        blogId: null,
        actor: { blogId: 'b1', nickname: 'anna', name: null },
      } as never),
    ).toBe('/u/-/p1')
  })
})
