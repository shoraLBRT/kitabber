import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import UiModal from '../../components/ui/UiModal.vue'
import { firstComments, nestComments, type Comment, type CommentsState } from '../../api/comments'
import { treePart } from '../../composables/useGradualTree'
import { comment } from './factory'

// A long tree is drawn in parts (#449, ADR-0235); how long the parts take in a browser is in e2e/comments.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const threads = (count: number, from = 0) =>
  Array.from({ length: count }, (_, i) => comment(`c${from + i}`, null, 1))
const found = (comments: Comment[]): CommentsState => ({ status: 'found', comments, maxDepth: 8 })

let view: ReturnType<typeof mountTree>

function mountTree(state: CommentsState) {
  return mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: true,
      state,
      authors: new Map(),
      branches: {},
      commentLink: (id: string) => `/p#comment-${id}`,
      canBlock: true,
    },
    global: { stubs },
  })
}

const ids = () => view.findAll('[data-testid="comment"]').map((item) => item.attributes('data-comment-id'))
const busy = () => view.get('[data-testid="comment-tree"]').attributes('aria-busy')
const part = () => vi.advanceTimersToNextTimerAsync()

beforeEach(() => void vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] }))

afterEach(() => {
  view?.unmount()
  vi.restoreAllMocks()
  vi.useRealTimers()
})

describe('firstComments', () => {
  const roots = nestComments([
    comment('1', null, 1, 1),
    comment('1.1', '1', 2),
    comment('2', null, 1, 9),
    comment('2.1', '2', 2),
    comment('2.2', '2', 2),
  ])

  it('takes whole branches as they are and cuts the one that does not fit', () => {
    const first = firstComments(roots, 4)
    expect(first[0]).toBe(roots[0])
    expect(first[1]!.replies.map((reply) => reply.comment.id)).toEqual(['2.1'])
    expect(first[1]!.replies[0]).toBe(roots[1]!.replies[0])
  })

  it('offers no more replies of a branch that is cut', () => {
    expect(roots[1]!.hidden).toBe(7)
    expect(firstComments(roots, 4)[1]!.hidden).toBe(0)
    expect(firstComments(roots, 5)[1]).toBe(roots[1])
  })

  it('stops at the count', () => {
    expect(firstComments(roots, 2)).toEqual([roots[0]])
    expect(firstComments(roots, 0)).toEqual([])
  })
})

describe('CommentTree: a long tree', () => {
  it('draws a short tree at once', () => {
    view = mountTree(found(threads(treePart)))
    expect(ids()).toHaveLength(treePart)
    expect(busy()).toBeUndefined()
  })

  it('draws a long tree in parts, in its order, busy until it is whole', async () => {
    const all = threads(treePart * 2 + 1)
    view = mountTree({ status: 'loading' })
    await view.setProps({ state: found(all) })
    expect(ids()).toEqual(all.slice(0, treePart).map((c) => c.id))
    expect(busy()).toBe('true')
    expect(view.get('[data-testid="comments-count"]').text()).toBe(String(all.length))
    const first = view.get('[data-comment-id="c0"]').element

    await part()
    expect(ids()).toHaveLength(treePart * 2)
    await part()
    expect(ids()).toEqual(all.map((c) => c.id))
    expect(busy()).toBeUndefined()
    expect(view.get('[data-comment-id="c0"]').element).toBe(first)
    expect(vi.getTimerCount()).toBe(0)
  })

  it('draws one long branch in parts too', async () => {
    const replies = Array.from({ length: treePart }, (_, i) => comment(`r${i}`, 'root', 2))
    view = mountTree(found([comment('root', null, 1, treePart + 5), ...replies]))
    expect(ids()).toHaveLength(treePart)
    expect(view.find('[data-testid="comment-more"]').exists()).toBe(false)
    await part()
    expect(ids()).toHaveLength(treePart + 1)
    expect(view.get('[data-testid="comment-more"]').text()).toContain('5')
  })

  it('keeps what is drawn when a comment comes meanwhile, and shows one at once when whole', async () => {
    const all = threads(treePart + 5)
    view = mountTree(found(all))
    await view.setProps({ state: found([comment('early', null, 1), ...all]) })
    expect(ids()).toEqual(['early', ...all.slice(0, treePart).map((c) => c.id)])
    await part()
    expect(busy()).toBeUndefined()
    await view.setProps({ state: found([...threads(treePart * 2, 100), ...all]) })
    expect(ids()).toHaveLength(treePart * 3 + 5)
  })

  it('draws in parts again when another order is read', async () => {
    view = mountTree(found(threads(treePart + 5)))
    await part()
    await view.setProps({ state: { status: 'loading' } })
    await view.setProps({ state: found(threads(treePart + 5)) })
    expect(ids()).toHaveLength(treePart)
  })

  it('draws the whole tree at once in the background', () => {
    vi.spyOn(document, 'hidden', 'get').mockReturnValue(true)
    view = mountTree(found(threads(treePart * 3)))
    expect(ids()).toHaveLength(treePart * 3)
  })

  it('waits for a comment until it is in the page', async () => {
    view = mountTree(found(threads(treePart * 2)))
    const drawn = vi.fn()
    const { whenDrawn } = view.vm as unknown as { whenDrawn: (id: string) => Promise<void> }
    void whenDrawn(`c${treePart}`).then(drawn)
    await flushPromises()
    expect(drawn).not.toHaveBeenCalled()
    await part()
    await flushPromises()
    expect(drawn).toHaveBeenCalledOnce()
    expect(view.find(`[data-comment-id="c${treePart}"]`).exists()).toBe(true)
    await whenDrawn('c0')
    await whenDrawn('missing')
  })

  it('makes no dialog for a menu that was not opened', () => {
    view = mountTree(found(threads(3)))
    expect(view.findAll('[data-testid="comment-menu"]')).toHaveLength(3)
    expect(view.findAllComponents(UiModal)).toHaveLength(0)
  })
})
