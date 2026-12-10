import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import type { Profile } from '../../api/profiles'
import {
  deletePost,
  isUnpublished,
  pinPost,
  unpublishPost,
  lookUpPost,
  postIdOf,
  postPath,
  postText,
  type Post,
  type PostLookup,
} from '../../api/posts'
import PostView from '../../components/post/PostView.vue'

// The address of a post (E07-02, ADR-0041) and the post page's states; the redirects against the fake API are in
// e2e/post.spec.ts, the slug itself in the backend's PostSlugTests.
const id = '0195f3a0-0000-7000-8000-0000000000c1'

const anna: Profile = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  description: null,
  registeredAt: null,
  avatarId: null,
  avatarUrl: null,
  avatarSources: [],
  verified: false,
  subscriberCount: 0,
  subscribed: false,
  blocked: false,
  onboardingPending: false,
  notifyNewPosts: false,
  hidden: false,
  noIndex: false,
  cover: null,
}
const books: Profile = {
  ...anna,
  id: '0195f3a0-0000-7000-8000-0000000000b4',
  type: 'topic',
  name: 'Книги',
  nickname: 'books',
}

const post: Post = {
  id,
  blogId: anna.id,
  authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
  title: 'Привет, мир',
  slug: 'privet-mir',
  body: {
    version: 1,
    blocks: [
      { id: 'a', type: 'paragraph', data: { text: 'Первый <b>абзац</b>&nbsp;и&amp;' } },
      { id: 'b', type: 'delimiter', data: {} },
      { id: 'c', type: 'header', data: { text: 'Подзаголовок', level: 2 } },
    ],
  } as unknown as Post['body'],
  status: 'published',
  origin: 'native',
  source: null,
  createdAt: '2026-11-20T10:00:00Z',
  updatedAt: '2026-11-20T10:00:00Z',
  publishedAt: '2026-11-20T10:00:00Z',
  images: {},
  imagePreviews: {},
  mentions: {},
  viewCount: 0,
  revision: 1,
  comments: 'everyone',
  readingMinutes: 0,
  underReview: false,
  premoderated: false,
  editorial: false,
  homePinned: false,
  noIndex: false,
}

describe('post address', () => {
  it('takes the id from <id>-<slug> and from the id alone', () => {
    expect(postIdOf(`${id}-privet-mir`)).toBe(id)
    expect(postIdOf(id.toUpperCase())).toBe(id)
    expect(postIdOf(`${id}-любой-слаг`)).toBe(id)
  })

  it('finds no id in segments that are not a post', () => {
    for (const segment of ['comments', '', `${id}x`, id.slice(0, 35), 'privet-mir'])
      expect(postIdOf(segment), segment).toBeNull()
  })

  it('has one scheme for a blog and a topic', () => {
    expect(postPath(anna, post)).toBe(`/u/anna/${id}-privet-mir`)
    expect(postPath(books, post)).toBe(`/books/${id}-privet-mir`)
    expect(postPath({ ...anna, nickname: null }, post)).toBe(`/u/${anna.id}/${id}-privet-mir`)
  })

  it('ends with the id alone for a post without a title', () => {
    expect(postPath(anna, { id, slug: null })).toBe(`/u/anna/${id}`)
  })
})

function clientAnswering(answers: Record<string, { status: number; body: unknown }>) {
  const fetch = vi.fn(async (request: Request) => {
    const answer = answers[new URL(request.url).pathname] ?? { status: 404, body: {} }
    return new Response(JSON.stringify(answer.body), {
      status: answer.status,
      headers: { 'content-type': 'application/json' },
    })
  })
  return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
}

describe('lookUpPost', () => {
  it('finds the post by the id of the segment and gives its canonical address', async () => {
    const { client, fetch } = clientAnswering({
      [`/api/v1/posts/${id}`]: { status: 200, body: post },
      [`/api/v1/profiles/${anna.id}`]: { status: 200, body: anna },
    })
    expect(await lookUpPost(client, `${id}-staryy-slag`)).toEqual({
      status: 'found',
      post,
      blog: anna,
      author: anna,
      path: `/u/anna/${id}-privet-mir`,
      own: false,
      coAuthored: false,
    })
    expect(fetch.mock.calls[0]![0].url).toBe(`http://api.test/api/v1/posts/${id}`)
    // In a personal blog the blog is the author's: no third request.
    expect(fetch).toHaveBeenCalledTimes(2)
  })

  // E07-05 (ADR-0053): the post is the reader's own when the account of their session wrote it.
  it('says whether the reader wrote the post', async () => {
    const answers = {
      [`/api/v1/posts/${id}`]: { status: 200, body: post },
      [`/api/v1/profiles/${anna.id}`]: { status: 200, body: anna },
    }
    const author = post.authorAccountId.toUpperCase()
    expect(await lookUpPost(clientAnswering(answers).client, id, author)).toMatchObject({ own: true })
    expect(await lookUpPost(clientAnswering(answers).client, id, anna.id)).toMatchObject({ own: false })
    expect(await lookUpPost(clientAnswering(answers).client, id, null)).toMatchObject({ own: false })
  })

  // E07-04 (ADR-0050): in a topic the author is the personal blog of the post's account.
  it('looks the author of a post in a topic up by the account', async () => {
    const inTopic = { ...post, blogId: books.id }
    const { client } = clientAnswering({
      [`/api/v1/posts/${id}`]: { status: 200, body: inTopic },
      [`/api/v1/profiles/${books.id}`]: { status: 200, body: books },
      [`/api/v1/profiles/by-account/${post.authorAccountId}`]: { status: 200, body: anna },
    })
    expect(await lookUpPost(client, id)).toMatchObject({ status: 'found', blog: books, author: anna })

    const noAuthor = clientAnswering({
      [`/api/v1/posts/${id}`]: { status: 200, body: inTopic },
      [`/api/v1/profiles/${books.id}`]: { status: 200, body: books },
    })
    expect(await lookUpPost(noAuthor.client, id)).toMatchObject({
      status: 'found',
      blog: books,
      author: null,
    })
  })

  it('does not ask the API about a segment that is not a post', async () => {
    const { client, fetch } = clientAnswering({})
    expect(await lookUpPost(client, 'comments')).toEqual({ status: 'not-found' })
    expect(fetch).not.toHaveBeenCalled()
  })

  it('tells a missing post from a failure', async () => {
    expect(await lookUpPost(clientAnswering({}).client, id)).toEqual({ status: 'not-found' })
    const failing = clientAnswering({ [`/api/v1/posts/${id}`]: { status: 500, body: {} } })
    expect(await lookUpPost(failing.client, id)).toEqual({ status: 'error' })
  })

  // E04-10 (ADR-0128): the author hid the profile and keeps the posts from guests.
  it('tells a guest to sign in for a post its author keeps from guests', async () => {
    const kept = clientAnswering({
      [`/api/v1/posts/${id}`]: { status: 403, body: { code: 'posts.sign_in_required' } },
    })
    expect(await lookUpPost(kept.client, id)).toEqual({ status: 'sign-in' })
  })
})

// E07-05 (ADR-0053): deleting asks the API with DELETE and gives its status, which the site's server passes on.
describe('deletePost', () => {
  it('deletes the post by its id and gives the status of the answer', async () => {
    for (const status of [204, 403, 404]) {
      const fetch = vi.fn(async (_request: Request) => new Response(status === 204 ? null : '{}', { status }))
      const client = createApiClient({ baseUrl: 'http://api.test', fetch })
      expect(await deletePost(client, id)).toBe(status)
      const request = fetch.mock.calls[0]![0]
      expect(request.method).toBe('DELETE')
      expect(request.url).toBe(`http://api.test/api/v1/posts/${id}`)
    }
  })
})

// E04-07 (ADR-0126): pinning asks the API with PUT, unpinning with DELETE, and gives the post or the refusal's status.
describe('pinPost', () => {
  it('pins and unpins the post by its id', async () => {
    const fetch = vi.fn(async (_request: Request) => Response.json({ ...post, pinnedAt: null }))
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await pinPost(client, id, true)).toMatchObject({ post: { id: post.id } })
    expect(await pinPost(client, id, false)).toMatchObject({ post: { id: post.id } })
    expect(fetch.mock.calls.map(([request]) => request.method)).toEqual(['PUT', 'DELETE'])
    expect(fetch.mock.calls[0]![0].url).toBe(`http://api.test/api/v1/posts/${id}/pin`)
  })

  it('gives the status of a refusal', async () => {
    const fetch = vi.fn(async () => Response.json({ code: 'posts.pin_not_own_blog' }, { status: 403 }))
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await pinPost(client, id, true)).toEqual({ status: 403 })
  })
})

// E07-08 (ADR-0155): taking a post off asks the API with POST and gives the draft or the refusal's status; a post taken
// off is gone for other readers and marked for its author.
describe('unpublishPost', () => {
  it('takes the post off by its id and gives the draft', async () => {
    const draft = { ...post, status: 'draft' }
    const fetch = vi.fn(async (_request: Request) => Response.json(draft))
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await unpublishPost(client, id)).toEqual({ post: draft })
    expect(fetch.mock.calls[0]![0].method).toBe('POST')
    expect(fetch.mock.calls[0]![0].url).toBe(`http://api.test/api/v1/posts/${id}/unpublish`)
    expect(isUnpublished(draft)).toBe(true)
    expect(isUnpublished(post)).toBe(false)
    expect(isUnpublished({ status: 'draft', publishedAt: null })).toBe(false)
  })

  it('gives the status of a refusal', async () => {
    const fetch = vi.fn(async () => Response.json({ code: 'posts.not_published' }, { status: 409 }))
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })
    expect(await unpublishPost(client, id)).toEqual({ status: 409 })
  })

  it('looks a post taken off up as gone', async () => {
    const gone = clientAnswering({
      [`/api/v1/posts/${id}`]: { status: 410, body: { code: 'posts.post_unpublished' } },
    })
    expect(await lookUpPost(gone.client, id)).toEqual({ status: 'gone' })
  })

  // E15-07, ADR-0191: a post blocked on a request of an authority, with who asked.
  it('looks a blocked post up as blocked with who asked', async () => {
    const blocked = clientAnswering({
      [`/api/v1/posts/${id}`]: {
        status: 451,
        body: { code: 'posts.legal_block', authority: 'Роскомнадзор' },
      },
    })
    expect(await lookUpPost(blocked.client, id)).toEqual({ status: 'blocked', authority: 'Роскомнадзор' })
  })
})

describe('PostView', () => {
  // The comments read the API themselves; tests/comments covers them.
  const stubs = {
    NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' },
    PostComments: {
      props: ['postId'],
      template: '<div data-testid="post-comments-stub" :data-post="postId" />',
    },
    // The reposts read the API themselves; tests/reposts covers them.
    PostRepostsSection: {
      props: ['postId', 'canRepost'],
      template: '<div data-testid="post-reposts-stub" :data-post="postId" />',
    },
  }
  const mountView = (state: PostLookup | { status: 'loading' }) =>
    mount(PostView, { props: { state }, global: { stubs } })

  it('shows the moderation warning above the post, and none without it (E15-06)', () => {
    const found = (moderationWarning: string | null) =>
      mountView({
        status: 'found',
        post: { ...post, moderationWarning },
        blog: anna,
        author: anna,
        path: postPath(anna, post),
        own: false,
      })
    const warned = found('Заголовок вводит в заблуждение.')
    const warning = warned.get('[data-testid="moderation-warning"]')
    expect(warning.text()).toContain('Предупреждение от модерации')
    expect(warning.get('[data-testid="moderation-warning-text"]').text()).toBe(
      'Заголовок вводит в заблуждение.',
    )
    // It comes before the post's header.
    expect(warned.get('[data-testid="post"]').element.firstElementChild?.getAttribute('data-testid')).toBe(
      'moderation-warning',
    )
    expect(found(null).find('[data-testid="moderation-warning"]').exists()).toBe(false)
  })

  it('shows the author, the date, the title and the text of the post', () => {
    const wrapper = mountView({
      status: 'found',
      post,
      blog: anna,
      author: anna,
      path: postPath(anna, post),
      own: false,
    })
    expect(wrapper.get('h1').text()).toBe('Привет, мир')
    const author = wrapper.get('[data-testid="post-author"]')
    expect(author.attributes('href')).toBe('/u/anna')
    expect(author.text()).toContain('Анна')
    // The blog is the author's own: it is not named twice.
    expect(wrapper.find('[data-testid="post-blog"]').exists()).toBe(false)
    const date = wrapper.get('time[data-testid="post-date"]')
    expect(date.attributes('datetime')).toBe('2026-11-20T10:00:00Z')
    expect(date.text()).toContain('20 ноября 2026')
    const body = wrapper.get('[data-testid="post-blocks"]')
    expect(body.get('p').html()).toContain('Первый <b>абзац</b>')
    expect(body.find('hr').exists()).toBe(true)
    expect(body.get('h2#h-c').text()).toBe('Подзаголовок')
    expect(wrapper.find('[data-testid="post-draft"]').exists()).toBe(false)
  })

  it('shows a post without a title without a heading, and a draft as a draft', () => {
    const draft = { ...post, title: null, slug: null, status: 'draft', publishedAt: null }
    const wrapper = mountView({
      status: 'found',
      post: draft,
      blog: books,
      author: anna,
      path: postPath(books, draft),
      own: false,
    })
    expect(wrapper.find('h1').exists()).toBe(false)
    expect(wrapper.get('[data-testid="post-author"]').attributes('href')).toBe('/u/anna')
    expect(wrapper.get('[data-testid="post-blog"]').attributes('href')).toBe('/books')
    expect(wrapper.get('[data-testid="post-draft"]').text()).toContain('черновик')
    expect(wrapper.find('[data-testid="post-date"]').exists()).toBe(false)
  })

  // E07-08 (ADR-0155): the author sees their post taken off marked so; anyone else gets the page that says it is gone.
  it('marks the author’s post taken off and tells another reader it is gone', () => {
    const takenOff = { ...post, status: 'draft' }
    const own = mountView({
      status: 'found',
      post: takenOff,
      blog: anna,
      author: anna,
      path: postPath(anna, takenOff),
      own: true,
    })
    expect(own.get('[data-testid="post-draft"]').text()).toBe('снят с публикации')

    const gone = mountView({ status: 'gone' })
    expect(gone.get('[data-testid="post-gone"] h1').text()).toBe('Пост снят с публикации')
    expect(gone.find('[data-testid="post"]').exists()).toBe(false)

    const blocked = mountView({ status: 'blocked', authority: 'Роскомнадзор' })
    expect(blocked.get('[data-testid="post-blocked"] h1').text()).toBe('Материал недоступен')
    expect(blocked.get('[data-testid="post-blocked"] p').text()).toBe(
      'Доступ к материалу ограничен по требованию: Роскомнадзор.',
    )
    expect(blocked.find('[data-testid="post"]').exists()).toBe(false)
  })

  // E07-09 (ADR-0156): a post edited after its first publication says so by the date, with the time of the edit.
  it('marks a post edited after its publication «изменено» with the time of the edit', () => {
    const edited = { ...post, editedAt: '2026-11-21T08:30:00Z' }
    const wrapper = mountView({
      status: 'found',
      post: edited,
      blog: anna,
      author: anna,
      path: postPath(anna, edited),
      own: false,
    })
    const mark = wrapper.get('time[data-testid="post-edited"]')
    expect(mark.attributes('datetime')).toBe('2026-11-21T08:30:00Z')
    expect(mark.attributes('title')).toMatch(/^Изменено 21 ноября 2026.*08:30$/)
    expect(mark.get('[aria-hidden="true"]').text()).toBe('изменено')

    const asPublished = mountView({ status: 'found', post, blog: anna, author: anna, path: '/p', own: false })
    expect(asPublished.find('[data-testid="post-edited"]').exists()).toBe(false)
  })

  it('goes without the author when their blog cannot be read', () => {
    const wrapper = mountView({
      status: 'found',
      post,
      blog: books,
      author: null,
      path: postPath(books, post),
      own: false,
    })
    expect(wrapper.find('[data-testid="post-author"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="post-blog"]').text()).toBe('Книги')
  })

  // E07-04: the action panel is a toolbar after the blocks; the like waits for E10-01, sharing copies the link.
  it('has the action panel with the like, the comments and sharing', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    const wrapper = mountView({
      status: 'found',
      post,
      blog: anna,
      author: anna,
      path: postPath(anna, post),
      own: false,
    })
    const bar = wrapper.get('[role="toolbar"]')
    expect(bar.attributes('aria-label')).toBe('Действия с постом')
    // Without the likes the page reads (E10-01) the like is shown and disabled; tests/likes covers it with them.
    expect(bar.get('[data-testid="post-like"]').attributes('disabled')).toBeDefined()
    expect(bar.get('[data-testid="post-comments"]').attributes('href')).toBe('#comments')
    expect(wrapper.find('#comments').exists()).toBe(true)
    // E07-07: on a wide screen «Поделиться» opens the list; tests/post/PostShare.spec.ts covers the rest of it.
    await bar.get('[data-testid="post-share"] button').trigger('click')
    await bar.get('[role="menuitem"][data-id="copy-link"]').trigger('click')
    expect(writeText).toHaveBeenCalledWith(`${window.location.origin}/u/anna/${id}-privet-mir`)
  })

  // E07-05 (ADR-0053): the «…» menu in the header holds the author's items for their own post; a reader's has
  // «Ответить постом» of a published post (E07-10, ADR-0163).
  it('puts the menu of the author or of a reader into the header', async () => {
    for (const [own, item] of [
      [true, 'Редактировать Закрепить в блоге История версий Статистика Соавтор Удалить'],
      [false, 'Ответить постом Скопировать ссылку'],
    ] as const) {
      const wrapper = mountView({
        status: 'found',
        post,
        blog: anna,
        author: anna,
        path: postPath(anna, post),
        own,
      })
      await wrapper.get('[data-testid="post-header"] button[aria-label="Меню поста"]').trigger('click')
      expect(wrapper.get('[role="menu"]').text()).toBe(item)
      wrapper.unmount()
    }
  })

  // E05-23 (ADR-0149): the preview draws the same header, title and blocks, and nothing that acts on the post.
  it('in the preview shows the post without the menu, the comments, the reposts and the action panel', () => {
    const draft = { ...post, status: 'draft', publishedAt: null }
    const found: PostLookup = {
      status: 'found',
      post: draft,
      blog: anna,
      author: anna,
      path: postPath(anna, draft),
      own: true,
    }
    const page = mountView(found)
    const preview = mount(PostView, { props: { state: found, preview: true }, global: { stubs } })

    expect(preview.get('h1').text()).toBe('Привет, мир')
    expect(preview.get('[data-testid="post-author"]').text()).toContain('Анна')
    expect(preview.get('[data-testid="post-draft"]').text()).toContain('черновик')
    expect(preview.get('[data-testid="post-blocks"]').html()).toBe(
      page.get('[data-testid="post-blocks"]').html(),
    )
    expect(page.find('button[aria-label="Меню поста"]').exists()).toBe(true)
    expect(preview.find('button[aria-label="Меню поста"]').exists()).toBe(false)
    expect(preview.find('[role="toolbar"]').exists()).toBe(false)
    expect(preview.find('#comments').exists()).toBe(false)
    expect(preview.find('[data-testid="post-reposts-stub"]').exists()).toBe(false)
  })

  it('offers the author pinning only for a published post in their own blog (E04-07)', async () => {
    const menu = async (state: PostLookup) => {
      const wrapper = mountView(state)
      await wrapper.get('[data-testid="post-header"] button[aria-label="Меню поста"]').trigger('click')
      const text = wrapper.get('[role="menu"]').text()
      wrapper.unmount()
      return text
    }
    const own = { status: 'found', blog: anna, author: anna, path: postPath(anna, post), own: true } as const
    expect(await menu({ ...own, post: { ...post, pinnedAt: '2026-11-21T10:00:00Z' } })).toBe(
      'Редактировать Открепить История версий Статистика Соавтор Удалить',
    )
    expect(await menu({ ...own, post: { ...post, status: 'draft' } })).toBe(
      'Редактировать История версий Удалить',
    )
    expect(await menu({ ...own, post, blog: books })).toBe(
      'Редактировать История версий Статистика Соавтор Удалить',
    )
  })

  it('opens the author’s post in the editor: a published one to edit, a draft as a draft (E07-16)', async () => {
    const own = { status: 'found', blog: anna, author: anna, path: postPath(anna, post), own: true } as const
    const edit = async (state: PostLookup) => {
      const wrapper = mountView(state)
      await wrapper.get('[data-testid="post-header"] button[aria-label="Меню поста"]').trigger('click')
      await wrapper.get('[data-id="edit"]').trigger('click')
      await flushPromises()
      const emitted = wrapper.emitted('edit')
      wrapper.unmount()
      return emitted
    }
    expect(await edit({ ...own, post })).toEqual([[`/write?post=${post.id}`]])
    expect(await edit({ ...own, post: { ...post, status: 'draft' } })).toEqual([[`/write?draft=${post.id}`]])

    const repost = mountView({ ...own, post: { ...post, repostOfPostId: post.id } })
    await repost.get('[data-testid="post-header"] button[aria-label="Меню поста"]').trigger('click')
    expect(repost.find('[data-id="edit"]').exists()).toBe(false)
    repost.unmount()
  })

  it('moves between the buttons of the panel with the arrow keys', async () => {
    const wrapper = mount(PostView, {
      props: {
        state: { status: 'found', post, blog: anna, author: anna, path: postPath(anna, post), own: false },
      },
      global: { stubs },
      attachTo: document.body,
    })
    const comments = wrapper.get('[data-testid="post-comments"]').element as HTMLElement
    const share = wrapper.get('[data-testid="post-share"] button').element as HTMLElement
    comments.focus()
    await wrapper.get('[role="toolbar"]').trigger('keydown', { key: 'ArrowRight' })
    expect(document.activeElement).toBe(share)
    await wrapper.get('[role="toolbar"]').trigger('keydown', { key: 'ArrowRight' })
    expect(document.activeElement).toBe(comments)
    wrapper.unmount()
  })

  // E07-13, ADR-0232.
  it('names the co-author in the header and shows the invitation to the invited person alone', () => {
    const boris = {
      id: 'b2',
      type: 'personal',
      name: 'Борис',
      nickname: 'boris',
      avatarSources: [],
      verified: false,
    }
    const shown = (extra: Partial<Post>, own = false) =>
      mountView({
        status: 'found',
        post: { ...post, ...extra },
        blog: anna,
        author: anna,
        path: postPath(anna, post),
        own,
      })
    const coAuthor = '[data-testid="post-co-author"]'
    const invitation = '[data-testid="co-author-invitation"]'

    const accepted = shown({ coAuthorAccountId: anna.id, coAuthor: boris })
    expect(accepted.get(coAuthor).text()).toContain('Борис')
    expect(accepted.get(coAuthor).attributes('href')).toBe('/u/boris')

    const forReader = shown({ coAuthorInvitation: { forReader: true, person: boris } })
    expect(forReader.get(invitation).text()).toContain('Анна приглашает вас')
    expect(forReader.find(coAuthor).exists()).toBe(false)
    expect(
      shown({ coAuthorInvitation: { forReader: false, person: boris } }, true)
        .find(invitation)
        .exists(),
    ).toBe(false)
    expect(shown({}).find(invitation).exists()).toBe(false)
  })

  it('shows loading, not found and a failure with a retry', async () => {
    expect(mountView({ status: 'loading' }).get('[data-testid="post-loading"]').attributes('aria-busy')).toBe(
      'true',
    )
    expect(mountView({ status: 'not-found' }).text()).toContain('Пост не найден')
    const failed = mountView({ status: 'error' })
    expect(failed.get('[role="alert"]').text()).toContain('попробуйте ещё раз')
    await failed.get('button').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })

  it('reads the text of the text blocks only', () => {
    expect(postText({ body: { version: 1, blocks: [] } as unknown as Post['body'] })).toEqual([])
  })
})
