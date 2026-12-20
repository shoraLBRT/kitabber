import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PostReplies from '../../components/post/PostReplies.vue'
import { createApiClient } from '../../api/client'
import { editableOf } from '../../api/drafts'
import { actionText } from '../../api/notifications'
import type { Post } from '../../api/posts'
import { appendReplies, loadReplies, replyCardOf, replyEditorPath, type ReplyCard } from '../../api/replies'
import type { RepliesState } from '../../composables/useReplies'
import { noPostMenuFeatures, postMenuItems } from '../../utils/post-menu'

// Reply posts (E07-10, ADR-0163): the list of a post's replies and its states, reading it, the editor's card of the
// target from the post's lookup, the target a draft keeps, «Ответить постом» in the menu and the notification's text.
// Both profiles against the fake API: e2e/replies.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const postId = '0195f3a0-0000-7000-8000-0000000000c1'
const anna = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}

function card(id: string, title: string): ReplyCard {
  return {
    id,
    state: 'shown',
    title,
    slug: null,
    blog: anna,
    author: anna,
    image: null,
    excerpt: 'Текст ответа.',
    publishedAt: '2026-11-20T10:00:00Z',
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
  }
}

function post(extra: Partial<Post> = {}): Post {
  return {
    id: postId,
    blogId: anna.id,
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
    title: 'Ответ',
    slug: 'otvet',
    body: { version: 1, blocks: [] } as never,
    status: 'draft',
    origin: 'native',
    source: null,
    createdAt: '2026-11-20T10:00:00Z',
    updatedAt: '2026-11-20T10:00:00Z',
    publishedAt: null,
    images: {},
    imagePreviews: {},
    mentions: {},
    viewCount: 0,
    revision: 1,
    comments: 'everyone',
    readingMinutes: 0,
    ...extra,
  } as Post
}

const mountList = (state: RepliesState) =>
  mount(PostReplies, { props: { postId, shownState: state }, global: { stubs } })

afterEach(() => vi.unstubAllGlobals())

describe('ответы на пост', () => {
  it('показывает скелетон, ошибку, пустой список и ответы с их числом', () => {
    // The skeleton holds the place of the empty text (#735), which only its size shows.
    const loading = mountList({ status: 'loading' }).get('[data-testid="replies-loading"]')
    expect(loading.get('[role="status"]').text()).toBe('Загружаем ответы')
    expect(loading.get('[aria-hidden="true"]').text()).toContain('Ответов пока нет.')
    expect(mountList({ status: 'error' }).find('[data-testid="replies-error"]').text()).toContain(
      'Не удалось загрузить ответы.',
    )
    const empty = mountList({ status: 'empty' })
    expect(empty.find('[data-testid="replies-empty"]').exists()).toBe(true)
    expect(empty.find('[data-testid="replies-title"]').text()).toBe('Ответы')

    const found = mountList({
      status: 'found',
      replies: [card('r2', 'Второй'), card('r1', 'Первый')],
      total: 5,
      hasMore: true,
    })
    expect(found.find('[data-testid="replies-title"]').text()).toBe('Ответы (5)')
    expect(found.findAll('[data-testid="reply-item"]').map((item) => item.text())).toEqual([
      expect.stringContaining('Второй'),
      expect.stringContaining('Первый'),
    ])
    expect(found.find('[data-testid="replies-more"]').exists()).toBe(true)
    expect(found.find('[data-testid="reply-open"]').text()).toBe('Ответить постом')
  })

  it('«Ответить постом» открывает редактор с целью ответа', async () => {
    const navigate = vi.fn()
    vi.stubGlobal('navigateTo', navigate)
    await mountList({ status: 'empty' }).find('[data-testid="reply-open"]').trigger('click')
    expect(navigate).toHaveBeenCalledWith(`/write?reply=${postId}`)
    expect(replyEditorPath(postId)).toBe(`/write?reply=${postId}`)
  })

  it('читает страницу ответов с курсором и не повторяет уже показанные', async () => {
    const fetch = vi.fn(
      async () =>
        new Response(JSON.stringify({ items: [card('r1', 'Первый')], nextCursor: 'next', total: 1 }), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
    )
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })

    const found = await loadReplies(client, postId, 'abc')

    expect(found).toEqual({
      status: 'found',
      page: { items: [card('r1', 'Первый')], nextCursor: 'next', total: 1 },
    })
    const asked = new URL((fetch.mock.calls[0] as unknown as [Request])[0].url)
    expect(asked.pathname).toBe(`/api/v1/posts/${postId}/replies`)
    expect(asked.searchParams.get('cursor')).toBe('abc')
    const failing = createApiClient({
      baseUrl: 'http://api.test',
      fetch: async () => new Response(null, { status: 502 }),
    })
    expect(await loadReplies(failing, postId, null)).toEqual({ status: 'error' })
    expect(
      appendReplies([card('r1', 'Первый')], [card('r1', 'Первый'), card('r0', 'Нулевой')]).map((r) => r.id),
    ).toEqual(['r1', 'r0'])
  })

  it('карточка цели в редакторе: найденный, снятый, скрытый и удалённый пост', () => {
    const found = replyCardOf(postId, {
      status: 'found',
      post: post({ status: 'published', title: 'Оригинал', publishedAt: '2026-11-20T10:00:00Z' }),
      blog: anna as never,
      author: anna as never,
      path: '/u/anna/x',
      own: false,
    })
    expect(found).toMatchObject({ id: postId, state: 'shown', title: 'Оригинал', author: { name: 'Анна' } })
    expect(replyCardOf(postId, { status: 'gone' })).toMatchObject({ state: 'unpublished' })
    expect(replyCardOf(postId, { status: 'blocked', authority: 'Суд' })).toMatchObject({ state: 'hidden' })
    expect(replyCardOf(postId, { status: 'sign-in' })).toMatchObject({ state: 'hidden' })
    expect(replyCardOf(postId, { status: 'not-found' })).toBeNull()
    expect(replyCardOf(postId, { status: 'error' })).toBeUndefined()
  })

  it('черновик хранит цель ответа с её карточкой; удалённый оригинал — без карточки', () => {
    const original = '0195f3a0-0000-7000-8000-0000000000d0'
    expect(
      editableOf(post({ replyToPostId: original, embeddedPosts: { [original]: card(original, 'Оригинал') } }))
        .replyTo,
    ).toEqual({ id: original, card: card(original, 'Оригинал') })
    expect(editableOf(post({ replyToPostId: original, embeddedPosts: {} })).replyTo).toEqual({
      id: original,
      card: null,
    })
    expect(editableOf(post()).replyTo).toBeUndefined()
  })

  it('«Ответить постом» есть в меню читателя, когда на пост можно ответить', () => {
    const ids = (own: boolean, canReply: boolean) =>
      postMenuItems(own, noPostMenuFeatures, false, false, null, false, false, false, canReply).map(
        (i) => i.id,
      )
    expect(ids(true, true)).not.toContain('reply')
    expect(ids(false, true)).toContain('reply')
    expect(ids(false, false)).not.toContain('reply')
  })

  it('уведомление об ответе постом', () => {
    expect(actionText({ type: 'post_reply' })).toBe('ответил постом на ваш пост')
  })
})
