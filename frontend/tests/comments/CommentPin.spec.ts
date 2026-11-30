import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import {
  pinComment,
  withComment,
  withDeleted,
  withPinned,
  type Comment,
  type CommentsState,
} from '../../api/comments'
import type { ApiClient } from '../../api/client'
import { useToast } from '../../composables/useToast'
import { commentMenuItems } from '../../utils/comment-menu'
import { comment } from './factory'

// The pinned comment (E09-12, docs/ui/comments.md, ADR-0167): the post author's «Закрепить» / «Открепить» on a comment
// under the post, the mark «Закреплено автором», the pinned thread moved first, and the calls of the API. The page
// against the fake API is in e2e/comment-pin.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }, teleport: true }
const now = Date.parse('2026-11-20T12:05:00Z')
const ids = (comments: readonly Comment[]) => comments.map((c) => c.id)

let wrapper: ReturnType<typeof mount>

function mountTree(
  comments: Comment[],
  extra: { postAuthor?: boolean; pin?: (id: string, pinned: boolean) => Promise<boolean> } = {},
) {
  const state: CommentsState = { status: 'found', comments, maxDepth: 8 }
  wrapper = mount(CommentTree, {
    props: { postId: 'p1', signedIn: true, state, authors: new Map(), branches: {}, ...extra },
    attachTo: document.body,
    global: { stubs },
  })
  return wrapper
}

const menuButton = (id: string) =>
  wrapper.find(`[data-comment-id="${id}"] button[aria-label="Меню комментария"]`)

afterEach(() => {
  wrapper?.unmount()
  useToast().clear()
})

describe('commentMenuItems: pin', () => {
  it('offers the post author «Закрепить» on a comment under the post, «Открепить» on the pinned one', () => {
    const root = comment('1', null, 1, 0, 'a2')
    // «Удалить ветку» comes last for the post's author (E09-13): tests/comments/CommentThread.spec.ts.
    expect(commentMenuItems(root, false, now, false, false, null, true).map((i) => i.id)).toEqual([
      'pin',
      'delete-thread',
    ])
    expect(
      commentMenuItems({ ...root, pinned: true }, false, now, false, false, null, true).map((i) => i.label),
    ).toEqual(['Открепить', 'Удалить ветку'])
    expect(
      commentMenuItems(comment('1.1', '1', 2, 0, 'a2'), false, now, false, false, null, true).map(
        (i) => i.id,
      ),
    ).toEqual(['delete-thread'])
    expect(commentMenuItems(root, false, now, false, false, null, false)).toEqual([])
    expect(commentMenuItems({ ...root, deleted: true }, false, now, false, false, null, true)).toEqual([])
  })
})

describe('withPinned', () => {
  const tree = [
    comment('1', null, 1, 1),
    comment('1.1', '1', 2),
    comment('2', null, 1, 1),
    comment('2.1', '2', 2),
    comment('3', null, 1),
  ]

  it('moves the pinned thread first and marks it alone', () => {
    const pinned = withPinned(tree, '2')
    expect(ids(pinned)).toEqual(['2', '2.1', '1', '1.1', '3'])
    expect(pinned.filter((c) => c.pinned).map((c) => c.id)).toEqual(['2'])
    const moved = withPinned(pinned, '3')
    expect(ids(moved)).toEqual(['3', '2', '2.1', '1', '1.1'])
    expect(moved.filter((c) => c.pinned).map((c) => c.id)).toEqual(['3'])
  })

  it('takes the pin off where the comment stands', () => {
    const unpinned = withPinned(withPinned(tree, '2'), null)
    expect(ids(unpinned)).toEqual(['2', '2.1', '1', '1.1', '3'])
    expect(unpinned.some((c) => c.pinned)).toBe(false)
  })

  it('keeps the pinned thread first when a new comment comes «по дате», and a stub is not pinned', () => {
    const pinned = withPinned(tree, '2')
    expect(ids(withComment(pinned, comment('4', null, 1), 'date'))).toEqual([
      '2',
      '2.1',
      '4',
      '1',
      '1.1',
      '3',
    ])
    expect(withDeleted(pinned, '2').find((c) => c.id === '2')?.pinned).toBe(false)
  })
})

describe('pinComment', () => {
  it('pins with PUT and unpins with DELETE, giving the status', async () => {
    const calls: unknown[] = []
    const record = (method: string) => async (path: string, init: unknown) => {
      calls.push([method, path, init])
      return { response: { status: method === 'PUT' ? 204 : 403 } }
    }
    const api = { PUT: record('PUT'), DELETE: record('DELETE') } as unknown as ApiClient
    expect(await pinComment(api, '1', true)).toBe(204)
    expect(await pinComment(api, '1', false)).toBe(403)
    expect(calls).toEqual([
      ['PUT', '/api/v1/comments/{id}/pin', { params: { path: { id: '1' } } }],
      ['DELETE', '/api/v1/comments/{id}/pin', { params: { path: { id: '1' } } }],
    ])
    const thrown = {
      PUT: async () => {
        throw new Error('offline')
      },
    } as unknown as ApiClient
    expect(await pinComment(thrown, '1', true)).toBe(0)
  })
})

describe('CommentTree: pinned comment', () => {
  it('marks the pinned comment «Закреплено автором»', async () => {
    mountTree([{ ...comment('1', null, 1), pinned: true }, comment('2', null, 1)])
    await flushPromises()
    expect(wrapper.get('[data-comment-id="1"] [data-testid="comment-pinned"]').text()).toBe(
      'Закреплено автором',
    )
    expect(wrapper.findAll('[data-testid="comment-pinned"]')).toHaveLength(1)
  })

  it('pins from the post author’s menu and says so; a failure is told', async () => {
    const pin = vi.fn(async () => true)
    mountTree([comment('1', null, 1, 0, 'a2')], { postAuthor: true, pin })
    await flushPromises()
    await menuButton('1').trigger('click')
    await flushPromises()
    await wrapper.get('[data-id="pin"]').trigger('click')
    await flushPromises()
    expect(pin).toHaveBeenCalledWith('1', true)
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Комментарий закреплён')

    pin.mockResolvedValueOnce(false)
    await menuButton('1').trigger('click')
    await flushPromises()
    await wrapper.get('[data-id="pin"]').trigger('click')
    await flushPromises()
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Не удалось закрепить комментарий')
  })

  it('gives a reader who did not write the post no «Закрепить»', async () => {
    mountTree([comment('1', null, 1, 0, 'a2')])
    await flushPromises()
    expect(menuButton('1').exists()).toBe(false)
  })
})
