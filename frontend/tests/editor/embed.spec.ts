import type { API, BlockAPI } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import type { ApiClient } from '../../api/client'
import { resolveEmbed, type EmbedResolution } from '../../api/embeds'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { toPostDocument } from '../../editor/document'
import { EmbedTool, embedMessages, embedPastePattern, type EmbedData } from '../../editor/embed'
import { embedPlayerUrl } from '../../utils/embeds'
import { viewBlocks } from '../../utils/post-blocks'

// E05-14, ADR-0140: the «Эмбед» block — a link the server recognises becomes an embed, any other a card; the editor
// keeps the service and the id only; the post page draws a facade and loads the service's iframe only when pressed.

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

function tool(resolve: (url: string) => Promise<EmbedResolution>, data: Partial<EmbedData> = {}) {
  const dispatchChange = vi.fn()
  const remove = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 2, getCurrentBlockIndex: () => 2, insert: vi.fn(), delete: remove },
    caret: { setToBlock: vi.fn() },
  } as unknown as API
  const instance = new EmbedTool({
    data,
    api,
    block: { id: 'e1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: { resolve },
  })
  const element = instance.render()
  const get = (testid: string) => element.querySelector<HTMLElement>(`[data-testid="${testid}"]`)!
  return { instance, element, get, dispatchChange, remove, api }
}

const youtube: EmbedResolution = {
  status: 'embed',
  service: 'youtube',
  id: 'dQw4w9WgXcQ',
  url: 'https://www.youtube.com/watch?v=dQw4w9WgXcQ',
  title: 'Ролик',
}

describe('EmbedTool', () => {
  it('starts empty with the link field and saves nothing into the document', () => {
    const { element, get, instance } = tool(async () => youtube)
    expect(element.dataset.state).toBe('empty')
    expect(get('embed-input').hidden).toBe(false)
    expect(
      toPostDocument({ blocks: [{ id: 'e1', type: 'embed', data: { ...instance.save() } }] }).blocks,
    ).toEqual([])
  })

  it('shows the loading state, then an embed with only the service, the id and the canonical link', async () => {
    const answer = deferred<EmbedResolution>()
    const resolve = vi.fn(() => answer.promise)
    const { element, get, instance, dispatchChange } = tool(resolve)
    ;(get('embed-input') as HTMLInputElement).value = ' https://youtu.be/dQw4w9WgXcQ?si=track '
    const done = instance.submit()
    expect(element.dataset.state).toBe('loading')
    expect(element.getAttribute('aria-busy')).toBe('true')
    answer.resolve(youtube)
    await done

    expect(resolve).toHaveBeenCalledWith('https://youtu.be/dQw4w9WgXcQ?si=track')
    expect(element.dataset.state).toBe('embed')
    expect(get('embed-preview').textContent).toBe('YouTubeРолик')
    expect(get('embed-status').textContent).toBe(embedMessages.later)
    // The editor never loads the service: no frame in the block.
    expect(element.querySelector('iframe')).toBeNull()
    expect(instance.save()).toEqual({
      service: 'youtube',
      id: 'dQw4w9WgXcQ',
      url: 'https://www.youtube.com/watch?v=dQw4w9WgXcQ',
      title: 'Ролик',
      caption: '',
    })
    expect(dispatchChange).toHaveBeenCalled()
  })

  it('hands a link off the allow list to a «Ссылка-карточка» block in its place (ADR-0144)', async () => {
    const { api, get, instance } = tool(async (url) => ({ status: 'card', url, title: '' }))
    ;(get('embed-input') as HTMLInputElement).value = 'https://example.com/a'
    await instance.submit()

    expect(api.blocks.insert).toHaveBeenCalledWith(
      'linkCard',
      { url: 'https://example.com/a', resolve: true },
      undefined,
      2,
      true,
      true,
    )
  })

  it('still opens an embed saved as a card before the link card block', () => {
    const { element, get } = tool(async () => youtube, {
      service: 'link',
      id: '',
      url: 'https://example.com/a',
      title: 'Статья',
    })
    expect(element.dataset.state).toBe('card')
    expect(get('embed-status').textContent).toBe(embedMessages.card)
    expect(get('embed-preview').textContent).toBe('example.comСтатья')
  })

  it('shows why a link cannot be used, keeps the field to fix it and retries a failure', async () => {
    const resolve = vi.fn<(url: string) => Promise<EmbedResolution>>(async () => ({ status: 'invalid' }))
    const { element, get, instance } = tool(resolve)
    ;(get('embed-input') as HTMLInputElement).value = 'не ссылка'
    await instance.submit()
    expect(element.dataset.state).toBe('error')
    expect(get('embed-status').getAttribute('role')).toBe('alert')
    expect(get('embed-status').textContent).toBe(embedMessages.invalid)
    expect(get('embed-input').closest<HTMLElement>('.ce-embed__form')!.hidden).toBe(false)
    expect(element.querySelector('[data-testid="embed-retry"]')).toBeNull()

    resolve.mockResolvedValueOnce({ status: 'error' })
    await instance.submit()
    expect(get('embed-status').textContent).toBe(embedMessages.error)
    resolve.mockResolvedValueOnce(youtube)
    get('embed-retry').click()
    await vi.waitFor(() => expect(element.dataset.state).toBe('embed'))
    expect(instance.save().service).toBe('youtube')
  })

  it('opens a saved embed as it is, and «Заменить» gives the link back to the field', () => {
    const { element, get, instance } = tool(async () => youtube, { ...youtube, caption: 'Подпись' })
    expect(element.dataset.state).toBe('embed')
    get('embed-replace').click()
    expect(element.dataset.state).toBe('empty')
    expect((get('embed-input') as HTMLInputElement).value).toBe('https://www.youtube.com/watch?v=dQw4w9WgXcQ')
    expect(instance.save().service).toBe('')
  })

  it('takes a pasted link of a known service, and only of one', async () => {
    const resolve = vi.fn(async () => youtube)
    const { instance, element } = tool(resolve)
    instance.onPaste({ detail: { data: 'https://rutube.ru/video/c0ffee/' } } as never)
    await vi.waitFor(() => expect(element.dataset.state).toBe('embed'))
    expect(resolve).toHaveBeenCalledWith('https://rutube.ru/video/c0ffee/')
    for (const link of [
      'https://www.youtube.com/watch?v=x',
      'https://youtu.be/x',
      'https://rutube.ru/video/x/',
      'https://vkvideo.ru/video-1_2',
      'https://vk.com/video-1_2',
      'https://t.me/durov/1',
    ])
      expect(embedPastePattern.test(link)).toBe(true)
    for (const link of ['https://example.com/x', 'https://youtube.com.evil.test/x', 'youtube.com/watch'])
      expect(embedPastePattern.test(link)).toBe(false)
  })
})

describe('resolveEmbed', () => {
  const client = (answers: Record<string, { status: number; data?: unknown }>) =>
    ({
      GET: vi.fn(async (path: string) => {
        const answer = answers[path] ?? { status: 500 }
        return { data: answer.status === 200 ? answer.data : undefined, response: { status: answer.status } }
      }),
    }) as unknown as ApiClient

  it('gives an embed of the allow list with the title of the link preview', async () => {
    const api = client({
      '/api/v1/editor/embeds': {
        status: 200,
        data: { service: 'telegram', id: 'durov/1', url: 'https://t.me/durov/1' },
      },
      '/api/v1/link-preview': { status: 200, data: { title: 'Пост' } },
    })
    expect(await resolveEmbed(api, 'https://t.me/s/durov/1')).toEqual({
      status: 'embed',
      service: 'telegram',
      id: 'durov/1',
      url: 'https://t.me/durov/1',
      title: 'Пост',
    })
  })

  it('gives a card without a title for a link off the list: the link card block asks for the rest', async () => {
    const api = client({
      '/api/v1/editor/embeds': { status: 422 },
      '/api/v1/link-preview': { status: 200, data: { title: 'Не нужен' } },
    })
    expect(await resolveEmbed(api, 'https://example.com')).toEqual({
      status: 'card',
      url: 'https://example.com',
      title: '',
    })
  })

  it('tells a bad link, a guest and a failure apart', async () => {
    expect(await resolveEmbed(client({ '/api/v1/editor/embeds': { status: 400 } }), 'x')).toEqual({
      status: 'invalid',
    })
    expect(await resolveEmbed(client({ '/api/v1/editor/embeds': { status: 401 } }), 'x')).toEqual({
      status: 'unauthorized',
    })
    expect(await resolveEmbed(client({}), 'x')).toEqual({ status: 'error' })
  })
})

describe('PostBlocks: an embed (E05-14)', () => {
  const doc = (data: Record<string, unknown>) => ({ version: 1, blocks: [{ id: 'e1', type: 'embed', data }] })

  it('is a facade until pressed, then a sandboxed lazy iframe of the player built from the service and the id', async () => {
    const wrapper = mount(PostBlocks, {
      props: { document: doc({ ...youtube, caption: 'Подпись <b>жирно</b>' }) },
    })
    const figure = wrapper.get('figure[data-testid="post-block-embed"]')
    expect(figure.find('iframe').exists()).toBe(false)
    expect(figure.get('[data-testid="embed-facade"]').text()).toContain('Ролик')
    expect(figure.get('[data-testid="embed-load"]').text()).toBe('Загрузить содержимое YouTube')
    expect(figure.get('figcaption').html()).toContain('Подпись <b>жирно</b>')

    await figure.get('[data-testid="embed-load"]').trigger('click')
    const frame = wrapper.get('[data-testid="embed-iframe"]')
    expect(frame.attributes()).toMatchObject({
      src: 'https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ',
      sandbox: 'allow-scripts allow-same-origin allow-presentation allow-popups',
      referrerpolicy: 'strict-origin-when-cross-origin',
      loading: 'lazy',
    })
  })

  it('builds every player of the allow list from its id and no other', () => {
    expect(embedPlayerUrl('rutube', 'c0ffee0123456789abcdef0123456789')).toBe(
      'https://rutube.ru/play/embed/c0ffee0123456789abcdef0123456789',
    )
    expect(embedPlayerUrl('vk', '-1_2')).toBe('https://vk.com/video_ext.php?oid=-1&id=2')
    expect(embedPlayerUrl('telegram', 'durov/1')).toBe('https://t.me/durov/1?embed=1')
    expect(embedPlayerUrl('vimeo', '7')).toBe('https://player.vimeo.com/video/7?dnt=1')
    expect(embedPlayerUrl('youtube', '"><script>')).toBeNull()
    expect(embedPlayerUrl('iframe', 'https://evil.test')).toBeNull()
    expect(embedPlayerUrl('constructor', 'x')).toBeNull()
  })

  it('draws a card for a link off the list or an id that does not fit, and nothing for a bad link', () => {
    const card = mount(PostBlocks, {
      props: { document: doc({ service: 'link', id: '', url: 'https://www.example.com/a', title: '' }) },
    })
    const link = card.get('[data-testid="embed-card"]')
    expect(link.attributes()).toMatchObject({
      href: 'https://www.example.com/a',
      rel: 'nofollow ugc noopener noreferrer',
    })
    expect(link.text()).toContain('example.com')
    expect(card.find('iframe').exists()).toBe(false)

    const forged = viewBlocks(doc({ service: 'youtube', id: '../evil', url: 'https://youtu.be/x' }))[0]!
    expect(forged).toMatchObject({ kind: 'embed', player: null })
    expect(viewBlocks(doc({ service: 'link', url: 'javascript:alert(1)' }))[0]!.kind).toBe('unknown')
  })
})
