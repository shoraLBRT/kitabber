import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import type { CommentsState } from '../../api/comments'
import type { BranchStatus } from '../../components/comments/context'
import type { Profile } from '../../api/profiles'
import { comment } from './factory'

// The states of the comment tree (E09-02, docs/ui/comments.md); the page against the fake API is in
// e2e/comments.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const anna = {
  id: 'b1',
  nickname: 'anna',
  name: 'Анна',
  avatarUrl: null,
  avatarSources: [],
} as unknown as Profile

function mountTree(
  state: CommentsState,
  extra: { branches?: Record<string, BranchStatus>; authors?: Map<string, Profile | null> } = {},
) {
  return mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: false,
      state,
      authors: extra.authors ?? new Map(),
      branches: extra.branches ?? {},
    },
    global: { stubs },
  })
}

const tree: CommentsState = {
  status: 'found',
  maxDepth: 8,
  comments: [
    comment('1', null, 1, 3),
    comment('1.1', '1', 2, 2),
    comment('1.1.1', '1.1', 3, 1),
    comment('2', null, 1),
  ],
}

describe('CommentTree', () => {
  it('shows a skeleton of three comments while the tree loads', () => {
    const view = mountTree({ status: 'loading' })
    expect(view.get('[data-testid="comments-loading"]').attributes('aria-busy')).toBe('true')
    expect(view.findAll('.comments__skeleton')).toHaveLength(3)
    expect(view.get('[role="status"]').text()).toBe('Загрузка комментариев')
  })

  it('offers «Повторить» when the tree fails to load', async () => {
    const view = mountTree({ status: 'error' })
    expect(view.get('[role="alert"]').text()).toBe('Не удалось загрузить комментарии.')
    await view.get('[data-testid="comments-error"] button').trigger('click')
    expect(view.emitted('retry')).toHaveLength(1)
  })

  it('says there are no comments yet', () => {
    const view = mountTree({ status: 'found', comments: [], maxDepth: 8 })
    expect(view.get('[data-testid="comments-empty"]').text()).toBe('Комментариев пока нет — будьте первым')
    expect(view.find('[data-testid="comments-count"]').exists()).toBe(false)
  })

  it('draws nested lists with the level of each comment and the count of all', () => {
    const view = mountTree(tree, { authors: new Map([['a1', anna]]) })
    expect(view.get('[data-testid="comments-count"]').text()).toBe('5')
    const items = view.findAll('[data-testid="comment"]')
    expect(items.map((item) => item.attributes('aria-level'))).toEqual(['1', '2', '3', '1'])
    expect(
      view.get('[data-comment-id="1.1.1"]').element.parentElement?.closest('li')?.dataset.commentId,
    ).toBe('1.1')
    expect(view.get('[data-testid="comment-author"]').text()).toBe('Анна')
    expect(view.get('[data-testid="comment-author"]').attributes('href')).toBe('/u/anna')
  })

  it('names a guest by the outside author and a native one without a profile as «Автор»', () => {
    const guest = {
      ...comment('g', null, 1),
      kind: 'guest',
      authorAccountId: null,
      guest: { name: 'Гость', url: null },
    }
    const view = mountTree({ status: 'found', comments: [guest, comment('n', null, 1)], maxDepth: 8 })
    expect(view.findAll('[data-testid="comment-author"]').map((author) => author.text())).toEqual([
      'Гость',
      'Автор',
    ])
  })

  // E19-14, ADR-0248: a guest comment from Telegram is marked, its name leads there, and it takes no reply and no like.
  const telegramGuest = {
    ...comment('g', null, 1),
    kind: 'guest' as const,
    authorAccountId: null,
    editableUntil: null,
    guest: { name: 'Иван', url: 'https://t.me/ivan' },
  }
  const mixedTree: CommentsState = {
    status: 'found',
    maxDepth: 8,
    comments: [
      comment('1', null, 1, 1),
      comment('1.1', '1', 2),
      telegramGuest,
      { ...telegramGuest, id: 'g.1', parentId: 'g', depth: 2 },
    ],
  }

  it('marks a guest comment «из Telegram», links its name there and offers it no reply', () => {
    const view = mountTree(mixedTree)
    const guest = view.get('[data-comment-id="g"]')
    expect(guest.get('[data-testid="telegram-mark"]').text()).toBe('из Telegram')
    const author = guest.get('[data-testid="comment-author"]')
    expect(author.attributes('href')).toBe('https://t.me/ivan')
    expect(author.attributes('target')).toBe('_blank')
    expect(guest.find('[data-testid="comment-reply"]').exists()).toBe(false)
    const native = view.get('[data-comment-id="1"]')
    expect(native.find(':scope > .comment__head [data-testid="telegram-mark"]').exists()).toBe(false)
    expect(native.find('[data-testid="comment-reply"]').exists()).toBe(true)
  })

  it('shows guest and native comments together or apart', async () => {
    const view = mountTree(mixedTree)
    const ids = () => view.findAll('[data-comment-id]').map((item) => item.attributes('data-comment-id'))
    const option = (id: string) => view.get(`[data-testid="comments-origin-${id}"]`)
    expect(view.get('[data-testid="comments-origin"]').attributes('aria-label')).toBe('Откуда комментарии')
    expect(option('all').attributes('aria-pressed')).toBe('true')
    expect(ids()).toEqual(['1', '1.1', 'g', 'g.1'])
    await option('telegram').trigger('click')
    expect(option('telegram').attributes('aria-pressed')).toBe('true')
    expect(ids()).toEqual(['g', 'g.1'])
    await option('platform').trigger('click')
    expect(ids()).toEqual(['1', '1.1'])
    await option('all').trigger('click')
    expect(ids()).toEqual(['1', '1.1', 'g', 'g.1'])
  })

  it('offers no choice of origin without guest comments, and says when the chosen kind has none', async () => {
    expect(mountTree(tree).find('[data-testid="comments-origin"]').exists()).toBe(false)
    const view = mountTree({ status: 'found', maxDepth: 8, comments: [telegramGuest] })
    await view.get('[data-testid="comments-origin-platform"]').trigger('click')
    expect(view.get('[data-testid="comments-empty"]').text()).toBe('Таких комментариев пока нет')
  })

  it('folds a branch by its line and unfolds it again', async () => {
    const view = mountTree(tree)
    const line = view.get('[data-comment-id="1"] > .comment__branch > [data-testid="comment-collapse"]')
    expect(line.attributes('aria-expanded')).toBe('true')
    expect(line.attributes('aria-label')).toBe('Свернуть ветку: 3 ответа')

    await line.trigger('click')
    expect(view.find('[data-comment-id="1.1"]').exists()).toBe(false)
    const expand = view.get('[data-testid="comment-expand"]')
    expect(expand.attributes('aria-expanded')).toBe('false')
    expect(expand.text()).toBe('Развернуть · 3 ответа')

    await expand.trigger('click')
    expect(view.find('[data-comment-id="1.1.1"]').exists()).toBe(true)
  })

  it('asks for the replies a read left out', async () => {
    const view = mountTree(tree)
    const more = view.get('[data-comment-id="1.1.1"] [data-testid="comment-more"]')
    expect(more.text()).toBe('Показать ещё 1 ответ')
    await more.trigger('click')
    expect(view.emitted('more')).toEqual([['1.1.1']])
  })

  it('shows a skeleton line while a branch loads and «Повторить» when it fails', () => {
    const loading = mountTree(tree, { branches: { '1.1.1': 'loading' } })
    expect(loading.find('[data-testid="comment-more"]').exists()).toBe(false)
    expect(loading.get('[data-testid="comment-more-loading"]').attributes('aria-busy')).toBe('true')

    const failed = mountTree(tree, { branches: { '1.1.1': 'error' } })
    expect(failed.get('[data-comment-id="1.1.1"] [role="alert"]').text()).toBe('Не удалось загрузить ответы.')
    expect(failed.get('[data-testid="comment-more"]').text()).toBe('Повторить')
  })
  // A thousand comments in a real browser: e2e/comments.spec.ts (happy-dom is too slow to time a render).
})

// The phone's tree (E09-06): a branch deeper than one read opens on its own screen; that screen is one branch.
describe('CommentTree on a phone', () => {
  const onPhone = (state: CommentsState, branch = false) =>
    mount(CommentTree, {
      props: {
        postId: 'p1',
        signedIn: true,
        state,
        authors: new Map(),
        branches: {},
        branchLink: (id: string) => `/u/anna/p1-slug/comments/${id}`,
        branch,
      },
      global: { stubs },
    })

  it('links the replies a read left out to the branch screen instead of reading them in place', () => {
    const view = onPhone(tree)
    expect(view.find('[data-testid="comment-more"]').exists()).toBe(false)
    const open = view.get('[data-comment-id="1.1.1"] [data-testid="comment-open-branch"]')
    expect(open.attributes('href')).toBe('/u/anna/p1-slug/comments/1.1.1')
    expect(open.text()).toBe('Открыть ветку (1) →')
    expect(open.attributes('aria-label')).toBe('Открыть ветку: 1 ответ')
  })

  it('draws a branch screen without the heading, the order and the form under the post', () => {
    const branch: CommentsState = {
      status: 'found',
      maxDepth: 8,
      comments: [comment('1.1', '1', 4, 1), comment('1.1.1', '1.1', 5)],
    }
    const view = onPhone(branch, true)
    expect(view.find('#comments-title').exists()).toBe(false)
    expect(view.find('[data-testid="comments-sort"]').exists()).toBe(false)
    expect(view.find('[data-testid="comment-form"]').exists()).toBe(false)
    expect(view.findAll('[data-testid="comment"]').map((item) => item.attributes('aria-level'))).toEqual([
      '4',
      '5',
    ])
    expect(view.get('[data-comment-id="1.1"]').element.parentElement?.dataset.testid).toBe('comment-tree')
    expect(view.get('[data-testid="comment-reply"]').text()).toBe('Ответить')
  })

  it('says when the branch is gone', () => {
    const view = onPhone({ status: 'not-found' }, true)
    expect(view.get('[data-testid="comments-not-found"]').text()).toBe(
      'Ветка не найдена: комментарий удалён или адрес набран с ошибкой.',
    )
    expect(view.find('[data-testid="comment-tree"]').exists()).toBe(false)
  })

  // #563, ADR-0191: asking again changes nothing, so there is no «Повторить», and no form.
  it('says the law keeps the comments back, with nothing to repeat or write', () => {
    const view = onPhone({ status: 'blocked' }, false)
    expect(view.get('[data-testid="comments-blocked"]').text()).toBe(
      'Комментарии недоступны: доступ к материалу ограничен по требованию закона.',
    )
    expect(view.find('[data-testid="comments-error"]').exists()).toBe(false)
    expect(view.find('[data-testid="comment-form"]').exists()).toBe(false)
  })
})
