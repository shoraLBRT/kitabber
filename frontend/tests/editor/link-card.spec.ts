import type { API, BlockAPI } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import type { ApiClient } from '../../api/client'
import { makeLinkCard, type LinkCardData, type LinkCardResolution } from '../../api/link-cards'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { toEditorData, toPostDocument } from '../../editor/document'
import { LinkCardTool, linkCardMessages } from '../../editor/link-card'
import { viewBlocks } from '../../utils/post-blocks'

// E05-13, ADR-0144: the «Ссылка-карточка» block — the server makes the card (its picture copied as the author's
// upload), a link without one stays a plain address; the post page draws the card as one link out, its picture from
// the post's own image links.

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

function tool(
  resolve: (url: string) => Promise<LinkCardResolution>,
  data: Partial<LinkCardData> & { resolve?: boolean } = {},
) {
  const dispatchChange = vi.fn()
  const remove = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 1, insert: vi.fn(), delete: remove },
  } as unknown as API
  const instance = new LinkCardTool({
    data,
    api,
    block: { id: 'l1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: { resolve },
  })
  const element = instance.render()
  const get = (testid: string) => element.querySelector<HTMLElement>(`[data-testid="${testid}"]`)
  return { instance, element, get, dispatchChange, remove }
}

const media = '0193a6c4-0000-7000-8000-000000000001'
const card: LinkCardResolution = {
  status: 'card',
  card: {
    url: 'https://news.test/story',
    title: 'Заголовок',
    description: 'Описание',
    siteName: 'Новости',
    image: media,
  },
  host: 'news.test',
  imageUrl: 'https://img.test/card-640.webp',
}

describe('LinkCardTool', () => {
  it('starts empty and saves nothing into the document', () => {
    const { element, get, instance } = tool(async () => card)
    expect(element.dataset.state).toBe('empty')
    expect(get('link-card-input')!.closest<HTMLElement>('.ce-embed__form')!.hidden).toBe(false)
    expect(
      toPostDocument({ blocks: [{ id: 'l1', type: 'linkCard', data: { ...instance.save() } }] }).blocks,
    ).toEqual([])
  })

  it('shows the loading state, then the card the server made with the picture it copied', async () => {
    const answer = deferred<LinkCardResolution>()
    const resolve = vi.fn(() => answer.promise)
    const { element, get, instance, dispatchChange } = tool(resolve)
    ;(get('link-card-input') as HTMLInputElement).value = ' https://news.test/story '
    const done = instance.submit()
    expect(element.dataset.state).toBe('loading')
    expect(element.getAttribute('aria-busy')).toBe('true')
    answer.resolve(card)
    await done

    expect(resolve).toHaveBeenCalledWith('https://news.test/story')
    expect(element.dataset.state).toBe('card')
    expect(get('link-card-preview')!.textContent).toBe('НовостиЗаголовокОписание')
    expect(get('link-card-image')!.getAttribute('src')).toBe('https://img.test/card-640.webp')
    expect(dispatchChange).toHaveBeenCalled()
    expect(
      toPostDocument({ blocks: [{ id: 'l1', type: 'linkCard', data: { ...instance.save() } }] }),
    ).toEqual({
      version: 1,
      blocks: [
        {
          id: 'l1',
          type: 'link',
          data: {
            url: 'https://news.test/story',
            title: 'Заголовок',
            description: 'Описание',
            siteName: 'Новости',
            image: media,
          },
        },
      ],
    })
  })

  it('keeps a link without a card as a plain address and says so', async () => {
    const { element, get, instance } = tool(async (url) => ({ status: 'plain', url }))
    ;(get('link-card-input') as HTMLInputElement).value = 'https://down.test/page'
    await instance.submit()

    expect(element.dataset.state).toBe('plain')
    expect(get('link-card-preview')!.textContent).toBe('https://down.test/page')
    expect(get('link-card-status')!.getAttribute('role')).toBe('status')
    expect(get('link-card-status')!.textContent).toBe(linkCardMessages.plain)
    expect(instance.save()).toEqual({
      url: 'https://down.test/page',
      title: '',
      description: '',
      siteName: '',
      image: '',
    })
  })

  it('shows why a link cannot be used, keeps the field to fix it and retries a failure', async () => {
    const resolve = vi.fn<(url: string) => Promise<LinkCardResolution>>(async () => ({ status: 'invalid' }))
    const { element, get, instance } = tool(resolve)
    ;(get('link-card-input') as HTMLInputElement).value = 'не ссылка'
    await instance.submit()
    expect(element.dataset.state).toBe('error')
    expect(get('link-card-status')!.getAttribute('role')).toBe('alert')
    expect(get('link-card-status')!.textContent).toBe(linkCardMessages.invalid)
    expect(get('link-card-retry')).toBeNull()

    resolve.mockResolvedValueOnce({ status: 'error' })
    await instance.submit()
    expect(get('link-card-status')!.textContent).toBe(linkCardMessages.error)
    resolve.mockResolvedValueOnce(card)
    get('link-card-retry')!.click()
    await vi.waitFor(() => expect(element.dataset.state).toBe('card'))
  })

  it('asks for the card at once for a link the embed block handed over', async () => {
    const resolve = vi.fn(async () => card)
    const { element } = tool(resolve, { url: 'https://news.test/story', resolve: true })
    expect(resolve).toHaveBeenCalledWith('https://news.test/story')
    await vi.waitFor(() => expect(element.dataset.state).toBe('card'))
  })

  it('opens a saved card or plain address as it was, and goes back to the field to replace the link', () => {
    const saved = tool(async () => card, { ...(card.status === 'card' ? card.card : {}), image: '' })
    expect(saved.element.dataset.state).toBe('card')
    const plain = tool(async () => card, { url: 'https://down.test/page' })
    expect(plain.element.dataset.state).toBe('plain')

    plain.get('link-card-replace')!.click()
    expect(plain.element.dataset.state).toBe('empty')
    expect((plain.get('link-card-input') as HTMLInputElement).value).toBe('https://down.test/page')
    plain.get('link-card-remove')!.click()
    expect(plain.remove).toHaveBeenCalledWith(1)
  })

  it('is the Editor.js tool linkCard of the document block link', () => {
    const data = { url: 'https://a.test/', title: '', description: '', siteName: '', image: '' }
    expect(toEditorData({ version: 1, blocks: [{ id: 'l1', type: 'link', data }] }).blocks[0]!.type).toBe(
      'linkCard',
    )
  })
})

describe('makeLinkCard', () => {
  function client(status: number, data?: unknown): ApiClient {
    return {
      POST: async () => ({ data: status === 200 ? data : undefined, response: { status } }),
    } as unknown as ApiClient
  }

  it('gives the card with empty strings for what the page lacks', async () => {
    const answer = {
      url: 'https://news.test/story',
      host: 'news.test',
      title: 'Заголовок',
      description: null,
      siteName: null,
      image: null,
      imageUrl: null,
    }
    expect(await makeLinkCard(client(200, answer), 'https://news.test/story')).toEqual({
      status: 'card',
      card: { url: 'https://news.test/story', title: 'Заголовок', description: '', siteName: '', image: '' },
      host: 'news.test',
      imageUrl: null,
    })
  })

  it('tells a plain address, a bad link, a guest and a failure apart', async () => {
    expect(await makeLinkCard(client(422), 'https://down.test/')).toEqual({
      status: 'plain',
      url: 'https://down.test/',
    })
    expect(await makeLinkCard(client(400), 'x')).toEqual({ status: 'invalid' })
    expect(await makeLinkCard(client(401), 'x')).toEqual({ status: 'unauthorized' })
    expect(await makeLinkCard(client(500), 'x')).toEqual({ status: 'error' })
  })
})

describe('PostBlocks: a link card (E05-13)', () => {
  const doc = (data: Record<string, unknown>) => ({ version: 1, blocks: [{ id: 'l1', type: 'link', data }] })

  it('is one link out with the picture from the post’s own image links', () => {
    const wrapper = mount(PostBlocks, {
      props: {
        document: doc({ ...(card.status === 'card' ? card.card : {}) }),
        images: { [media]: [{ url: 'https://img.test/card-640.webp', width: 640 }] },
      },
    })
    const link = wrapper.get('[data-testid="post-block-link"]')
    expect(link.element.tagName).toBe('A')
    expect(link.attributes('href')).toBe('https://news.test/story')
    expect(link.attributes('target')).toBe('_blank')
    expect(link.attributes('rel')).toBe('noopener noreferrer nofollow ugc')
    expect(link.text()).toContain('Заголовок')
    expect(link.text()).toContain('Описание')
    expect(link.html()).toContain('https://img.test/card-640.webp')
    expect(link.html()).not.toContain('news.test/picture')
  })

  it('is a plain address without a card, and nothing for a link that is not http(s)', () => {
    const plain = mount(PostBlocks, {
      props: {
        document: doc({ url: 'https://down.test/page', title: '', description: '', siteName: '', image: '' }),
      },
    })
    const address = plain.get('[data-testid="link-card-plain"]')
    expect(address.text()).toBe('https://down.test/page')
    expect(address.attributes('rel')).toBe('noopener noreferrer nofollow ugc')
    expect(address.attributes('target')).toBe('_blank')

    expect(viewBlocks(doc({ url: 'javascript:alert(1)' }))[0]!.kind).toBe('unknown')
  })
})
