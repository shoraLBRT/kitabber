import type { API, BlockAPI } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import type { components } from '../../api/schema'
import type { PostLookup } from '../../api/posts'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { toPostDocument } from '../../editor/document'
import { EmbedTool } from '../../editor/embed'
import {
  EmbeddedPostTool,
  embeddedPostMessages,
  ownPostIdOf,
  ownPostPattern,
} from '../../editor/embedded-post'
import { viewBlocks } from '../../utils/post-blocks'

// E05-20, ADR-0160: the «Встроенный пост» block — the address of a post of this site becomes a card that keeps the
// post's id alone; the post page draws the card the server gave for the reader, or a placeholder.

type EmbeddedPost = components['schemas']['EmbeddedPostView']

const id = '0198c0de-1111-7222-8333-944455556661'
const origin = 'https://site.test'
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

function tool(look: (id: string) => Promise<PostLookup>, post = id) {
  const dispatchChange = vi.fn()
  const remove = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 1, delete: remove, insert: vi.fn() },
  } as unknown as API
  const instance = new EmbeddedPostTool({
    data: { post },
    api,
    block: { id: 'e1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: { look },
  })
  const element = instance.render()
  const get = (testid: string) => element.querySelector<HTMLElement>(`[data-testid="${testid}"]`)!
  return { instance, element, get, dispatchChange, remove }
}

const found = (title: string | null): PostLookup =>
  ({
    status: 'found',
    post: { id, title },
    blog: { id: 'b1', name: 'Блог', nickname: 'anna', type: 'personal' },
    author: { id: 'b1', name: 'Анна', nickname: 'anna', type: 'personal' },
    path: `/anna/${id}`,
    own: false,
  }) as unknown as PostLookup

const flush = () => new Promise((done) => setTimeout(done, 0))

describe('own post addresses', () => {
  it('takes the id of a post address of this site, with or without the slug, a query or a fragment', () => {
    for (const address of [
      `${origin}/anna/${id}-pro-kotov`,
      `${origin}/anna/${id}`,
      `${origin}/nauka/${id.toUpperCase()}-pro-kotov/?utm=x#comments`,
      `${origin}/u/-/${id}`,
      `  ${origin}/anna/${id}  `,
    ])
      expect(ownPostIdOf(address, [origin])).toBe(id)
  })

  it('leaves other sites, other pages and lookalike hosts alone', () => {
    for (const address of [
      `https://evil.test/anna/${id}`,
      `${origin}.evil.test/anna/${id}`,
      `${origin}/anna`,
      `${origin}/${id}`,
      `${origin}/anna/${id}/edit`,
      `${origin}/anna/not-a-post`,
      `смотрите ${origin}/anna/${id}`,
    ])
      expect(ownPostIdOf(address, [origin])).toBeNull()
    expect(ownPostPattern([]).test(`${origin}/anna/${id}`)).toBe(false)
  })

  it('takes the page origin by default', () => {
    expect(ownPostIdOf(`${window.location.origin}/anna/${id}-slug`)).toBe(id)
  })
})

describe('EmbeddedPostTool', () => {
  it('shows the loading state, then the post with its title and blog, and saves the id alone', async () => {
    const answer = deferred<PostLookup>()
    const look = vi.fn(() => answer.promise)
    const { element, get, instance, dispatchChange } = tool(look)

    expect(element.dataset.state).toBe('loading')
    expect(get('embedded-post-status').textContent).toContain(embeddedPostMessages.loading)
    answer.resolve(found('Про котов'))
    await flush()

    expect(look).toHaveBeenCalledWith(id)
    expect(element.dataset.state).toBe('shown')
    expect(get('embedded-post-title').textContent).toBe('Про котов')
    expect(get('embedded-post-card').textContent).toContain('Анна')
    expect(dispatchChange).toHaveBeenCalled()
    expect(instance.save()).toEqual({ post: id })
    expect(
      toPostDocument({ blocks: [{ id: 'e1', type: 'embeddedPost', data: { ...instance.save() } }] }).blocks,
    ).toEqual([{ id: 'e1', type: 'embeddedPost', data: { post: id } }])
  })

  it('names a post without a title so', async () => {
    const { get } = tool(async () => found(null))
    await flush()
    expect(get('embedded-post-title').textContent).toBe(embeddedPostMessages.untitled)
  })

  it.each([
    [{ status: 'not-found' } as PostLookup, 'deleted', embeddedPostMessages.deleted],
    [{ status: 'gone' } as PostLookup, 'unpublished', embeddedPostMessages.unpublished],
    [{ status: 'sign-in' } as PostLookup, 'hidden', embeddedPostMessages.hidden],
  ])('says why there is no card: %o', async (answer, state, message) => {
    const { element, get } = tool(async () => answer)
    await flush()
    expect(element.dataset.state).toBe(state)
    expect(get('embedded-post-status').getAttribute('role')).toBe('status')
    expect(get('embedded-post-status').textContent).toBe(message)
    expect(get('embedded-post-card').hidden).toBe(true)
  })

  it('shows an error with a retry, and is removed by its button', async () => {
    const look = vi.fn(async (): Promise<PostLookup> => ({ status: 'error' }))
    const { element, get, remove } = tool(look)
    await flush()
    expect(element.dataset.state).toBe('error')
    expect(get('embedded-post-status').getAttribute('role')).toBe('alert')

    look.mockResolvedValueOnce(found('Про котов'))
    get('embedded-post-retry').click()
    await flush()
    expect(element.dataset.state).toBe('shown')

    get('embedded-post-remove').click()
    expect(remove).toHaveBeenCalledWith(1)
  })

  it('takes a pasted address of this site', async () => {
    const look = vi.fn(async () => found('Про котов'))
    const { instance } = tool(look, '')
    instance.onPaste({ detail: { data: `${window.location.origin}/anna/${id}-pro-kotov` } } as never)
    await flush()
    expect(look).toHaveBeenCalledWith(id)
    expect(instance.save()).toEqual({ post: id })
  })

  it('leaves a block without a post out of the document', () => {
    expect(
      toPostDocument({ blocks: [{ id: 'e1', type: 'embeddedPost', data: { post: '' } }] }).blocks,
    ).toEqual([])
  })
})

describe('EmbedTool and a post of this site', () => {
  it('puts a «Встроенный пост» in its place and never asks the server about the link', async () => {
    const resolve = vi.fn()
    const insert = vi.fn()
    const api = { blocks: { getBlockIndex: () => 3, insert } } as unknown as API
    const instance = new EmbedTool({
      data: {},
      api,
      block: { id: 'x', dispatchChange: vi.fn() } as unknown as BlockAPI,
      readOnly: false,
      config: { resolve },
    })
    const input = instance.render().querySelector<HTMLInputElement>('[data-testid="embed-input"]')!
    input.value = `${window.location.origin}/anna/${id}-pro-kotov`

    await instance.submit()

    expect(resolve).not.toHaveBeenCalled()
    expect(insert).toHaveBeenCalledWith('embeddedPost', { post: id }, undefined, 3, true, true)
  })
})

describe('the embedded post on the post page', () => {
  const document = { version: 1, blocks: [{ id: 'e1', type: 'embeddedPost', data: { post: id } }] }
  const card: EmbeddedPost = {
    id,
    state: 'shown',
    title: 'Про котов',
    slug: 'pro-kotov',
    blog: { id: 'b1', type: 'personal', name: 'Анна', nickname: 'anna', avatarSources: [], verified: false },
    author: {
      id: 'b1',
      type: 'personal',
      name: 'Анна',
      nickname: 'anna',
      avatarSources: [],
      verified: false,
    },
    image: null,
    excerpt: 'Коты спят 16 часов в сутки.',
    publishedAt: '2026-11-01T10:00:00Z',
    authorAccountId: null,
  }

  it('reads the block as the id alone', () => {
    expect(viewBlocks(document)).toEqual([{ kind: 'embeddedPost', key: 'e1', post: id }])
  })

  it('draws the card as one link to the post with the author, the title and the excerpt', () => {
    const wrapper = mount(PostBlocks, {
      props: { document, embeddedPosts: { [id]: card } },
      global: { stubs },
    })
    const link = wrapper.get('[data-testid="post-block-embedded-post"]')
    expect(link.attributes('href')).toBe(`/u/anna/${id}-pro-kotov`)
    expect(link.get('[data-testid="embedded-post-title"]').text()).toBe('Про котов')
    expect(link.get('[data-testid="embedded-post-author"]').text()).toBe('Анна')
    expect(link.text()).toContain('Коты спят 16 часов в сутки.')
    expect(link.find('time').attributes('datetime')).toBe('2026-11-01T10:00:00Z')
  })

  it.each([
    [undefined, 'Пост удалён'],
    [{ id, state: 'unpublished' } as EmbeddedPost, 'Пост снят с публикации'],
    [{ id, state: 'hidden' } as EmbeddedPost, 'Пост недоступен'],
  ])('draws a placeholder without a link for %o', (shown, text) => {
    const wrapper = mount(PostBlocks, {
      props: { document, embeddedPosts: shown ? { [id]: shown } : {} },
      global: { stubs },
    })
    const placeholder = wrapper.get('[data-testid="post-block-embedded-post-placeholder"]')
    expect(placeholder.text()).toBe(text)
    expect(placeholder.attributes('role')).toBe('note')
    expect(wrapper.find('a').exists()).toBe(false)
  })
})
