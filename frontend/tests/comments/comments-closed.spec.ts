import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import { commentsClosedOf, type CommentsClosed, type CommentsState } from '../../api/comments'
import { comment } from './factory'

// Who may comment (E05-24, docs/ui/comments.md, ADR-0150): when the post's author closed the comments to the reader, the
// tree shows why in place of the form, keeps the comments written and offers no «Ответить». The server checks it again
// on every comment (CommentPermissionApiTests); the page against the fake API is in e2e/post-settings.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

function mountTree(closed: CommentsClosed | null) {
  const state: CommentsState = { status: 'found', comments: [comment('1', null, 1)], maxDepth: 3, closed }
  return mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: true,
      state,
      authors: new Map(),
      branches: {},
      pending: {},
      failures: {},
      resume: null,
    },
    global: { stubs },
    attachTo: document.body,
  })
}

afterEach(() => {
  document.body.innerHTML = ''
})

describe('closed comments', () => {
  it('tells that the author closed them, keeps the comments and offers no reply', () => {
    const view = mountTree('nobody')
    expect(view.get('[data-testid="comments-closed"]').text()).toBe('Автор закрыл комментарии к этому посту.')
    expect(view.find('[data-testid="comment-form-open"]').exists()).toBe(false)
    expect(view.find('[data-comment-id="1"]').exists()).toBe(true)
    expect(view.find('[data-testid="comment-reply"]').exists()).toBe(false)
  })

  it('tells that only the subscribers comment', () => {
    const view = mountTree('subscribers')
    expect(view.get('[data-testid="comments-closed"]').text()).toBe(
      'Комментировать этот пост могут только подписчики автора.',
    )
  })

  it('tells a reader the author blocked that they cannot comment, with no form and no reply', () => {
    const view = mountTree('blocked')
    expect(view.get('[data-testid="comments-closed"]').text()).toBe(
      'Вы не можете комментировать посты этого автора: он вас заблокировал.',
    )
    expect(view.find('[data-testid="comment-form-open"]').exists()).toBe(false)
    expect(view.find('[data-testid="comment-reply"]').exists()).toBe(false)
  })

  it('shows the form and «Ответить» when the reader may write', () => {
    const view = mountTree(null)
    expect(view.find('[data-testid="comments-closed"]').exists()).toBe(false)
    expect(view.find('[data-testid="comment-form-open"]').exists()).toBe(true)
    expect(view.find('[data-testid="comment-reply"]').exists()).toBe(true)
  })

  it('reads only the names the server gives', () => {
    expect(commentsClosedOf('nobody')).toBe('nobody')
    expect(commentsClosedOf('subscribers')).toBe('subscribers')
    expect(commentsClosedOf('blocked')).toBe('blocked')
    expect(commentsClosedOf('friends')).toBeNull()
    expect(commentsClosedOf(null)).toBeNull()
  })
})
