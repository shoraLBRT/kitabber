import type { API, BlockAPI, BlockToolConstructorOptions } from '@editorjs/editorjs'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { GalleryTool, galleryMessages, type GalleryData } from '../../editor/gallery'
import { imageMessages, type ImageToolConfig, type ImageUpload } from '../../editor/image'
import { isEmptyDocument, toPostDocument } from '../../editor/document'
import { galleryGrid, galleryMaxItems, galleryRows } from '../../utils/gallery-layout'

// E05-12: the «Галерея» block — pictures added in a batch and uploaded each on its own, reordered and removed, the grid
// by count, the limit of pictures, and the document that keeps only uploaded pictures.

const files = (count: number) =>
  Array.from({ length: count }, (_, i) => new File([String(i)], `photo-${i}.jpg`, { type: 'image/jpeg' }))

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

function tool(config: Partial<ImageToolConfig> = {}, data: Partial<GalleryData> = {}) {
  const dispatchChange = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 0, getCurrentBlockIndex: () => 0, insert: vi.fn() },
    caret: { setToBlock: vi.fn() },
  } as unknown as API
  const instance = new GalleryTool({
    data,
    api,
    block: { id: 'g1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: {
      upload: async (file: File): Promise<ImageUpload> => ({ status: 'uploaded', media: `m-${file.name}` }),
      measure: async () => ({ width: 800, height: 600 }),
      preview: (file: File) => `blob:${file.name}`,
      ...config,
    },
  } as BlockToolConstructorOptions<Partial<GalleryData>, ImageToolConfig>)
  const element = instance.render()
  document.body.append(element)
  return { instance, element, dispatchChange }
}

const items = (element: HTMLElement) => [
  ...element.querySelectorAll<HTMLElement>('[data-testid="gallery-item"]'),
]
const rows = (element: HTMLElement) =>
  [...element.querySelectorAll<HTMLElement>('.ce-gallery__row')].map((row) => Number(row.dataset.size))
const media = (instance: GalleryTool) => instance.save().items.map((item) => item.media)
const press = (item: HTMLElement, testid: string) =>
  item.querySelector<HTMLButtonElement>(`[data-testid="${testid}"]`)!.click()

afterEach(() => document.body.replaceChildren())

describe('gallery layout', () => {
  it('puts the pictures in rows of one to three by count, never one alone after the first row', () => {
    expect([1, 2, 3, 4, 5, 6, 7, 8, 9, 10].map(galleryRows)).toEqual([
      [1],
      [2],
      [1, 2],
      [2, 2],
      [2, 3],
      [3, 3],
      [3, 2, 2],
      [2, 3, 3],
      [3, 3, 3],
      [3, 3, 2, 2],
    ])
    expect(galleryRows(0)).toEqual([])
    expect(galleryGrid(['a', 'b', 'c', 'd', 'e'])).toEqual([
      ['a', 'b'],
      ['c', 'd', 'e'],
    ])
  })
})

describe('gallery block', () => {
  it('starts empty with a button that opens a picker of several files', () => {
    const { element } = tool()
    const input = element.querySelector<HTMLInputElement>('[data-testid="gallery-input"]')!
    const click = vi.spyOn(input, 'click').mockImplementation(() => undefined)

    expect(element.dataset.state).toBe('empty')
    expect(input.multiple).toBe(true)
    expect(input.accept).toBe('image/*')
    element.querySelector<HTMLButtonElement>('[data-testid="gallery-add"]')!.click()
    expect(click).toHaveBeenCalledOnce()
    expect(element.querySelector<HTMLElement>('.ce-gallery__caption')!.hidden).toBe(true)
  })

  it('adds a batch: each picture shows at once under an indicator and uploads on its own', async () => {
    const first = deferred<ImageUpload>()
    const uploads = [first.promise, Promise.resolve<ImageUpload>({ status: 'uploaded', media: 'm-2' })]
    const { instance, element, dispatchChange } = tool({ upload: () => uploads.shift()! })

    instance.addFiles(files(2))
    expect(element.dataset.state).toBe('uploading')
    expect(element.getAttribute('aria-busy')).toBe('true')
    expect(items(element).map((item) => item.dataset.state)).toEqual(['uploading', 'uploading'])
    expect(items(element)[0]!.querySelector('[role="progressbar"]')).not.toBeNull()
    expect(items(element)[0]!.querySelector('img')!.getAttribute('src')).toBe('blob:photo-0.jpg')
    expect(rows(element)).toEqual([2])

    await vi.waitFor(() => expect(items(element)[1]!.dataset.state).toBe('ready'))
    expect(element.dataset.state).toBe('uploading')
    expect(media(instance)).toEqual(['m-2'])

    first.resolve({ status: 'uploaded', media: 'm-1' })
    await vi.waitFor(() => expect(element.dataset.state).toBe('ready'))
    expect(media(instance)).toEqual(['m-1', 'm-2'])
    expect(instance.save().items[0]).toEqual({ media: 'm-1', width: 800, height: 600 })
    expect(dispatchChange).toHaveBeenCalledTimes(2)
  })

  it('reorders pictures with the buttons and removes one; the grid follows the count', async () => {
    const { instance, element, dispatchChange } = tool()
    instance.addFiles(files(3))
    await vi.waitFor(() => expect(element.dataset.state).toBe('ready'))
    expect(rows(element)).toEqual([1, 2])
    dispatchChange.mockClear()

    const [first, , third] = items(element)
    expect(first!.querySelector<HTMLButtonElement>('[data-testid="gallery-earlier"]')!.disabled).toBe(true)
    expect(third!.querySelector<HTMLButtonElement>('[data-testid="gallery-later"]')!.disabled).toBe(true)
    expect(first!.getAttribute('aria-label')).toBe('Фото 1 из 3')

    press(third!, 'gallery-earlier')
    expect(media(instance)).toEqual(['m-photo-0.jpg', 'm-photo-2.jpg', 'm-photo-1.jpg'])
    expect(document.activeElement?.getAttribute('aria-label')).toBe(galleryMessages.earlier)
    press(items(element)[0]!, 'gallery-later')
    expect(media(instance)).toEqual(['m-photo-2.jpg', 'm-photo-0.jpg', 'm-photo-1.jpg'])

    press(items(element)[2]!, 'gallery-remove')
    expect(media(instance)).toEqual(['m-photo-2.jpg', 'm-photo-0.jpg'])
    expect(rows(element)).toEqual([2])
    expect(dispatchChange).toHaveBeenCalledTimes(3)
  })

  it('a failed picture shows why and can be retried; the others stay and are saved', async () => {
    let fail = true
    const { instance, element } = tool({
      upload: async (file: File): Promise<ImageUpload> =>
        file.name === 'photo-1.jpg' && fail
          ? { status: 'unsupported' }
          : { status: 'uploaded', media: file.name },
    })

    instance.addFiles(files(2))
    await vi.waitFor(() => expect(element.dataset.state).toBe('error'))
    const failed = items(element)[1]!
    expect(failed.dataset.state).toBe('error')
    expect(failed.querySelector('[role="alert"]')!.textContent).toBe(imageMessages.unsupported)
    expect(media(instance)).toEqual(['photo-0.jpg'])

    fail = false
    press(failed, 'gallery-retry')
    await vi.waitFor(() => expect(element.dataset.state).toBe('ready'))
    expect(media(instance)).toEqual(['photo-0.jpg', 'photo-1.jpg'])
  })

  it(`takes at most ${galleryMaxItems} pictures and says the rest were not added`, async () => {
    const { instance, element } = tool()
    const notice = element.querySelector<HTMLElement>('.ce-gallery__notice')!
    expect(notice.hidden).toBe(true)

    instance.addFiles(files(galleryMaxItems - 2))
    instance.addFiles(files(4))
    expect(items(element)).toHaveLength(galleryMaxItems)
    expect(notice.hidden).toBe(false)
    expect(notice.textContent).toBe('В галерее не больше 10 фото: лишние не добавлены.')
    expect(element.querySelector('[data-testid="gallery-add"]')).toBeNull()
    expect(rows(element)).toEqual([3, 3, 2, 2])
    await vi.waitFor(() => expect(element.dataset.state).toBe('ready'))
    expect(instance.save().items).toHaveLength(galleryMaxItems)
  })

  it('renders saved pictures again from its data (undo, redo, an opened draft)', () => {
    const { instance, element } = tool(
      {},
      {
        items: [
          { media: 'a', width: 4, height: 3 },
          { media: 'b', width: 3, height: 4 },
        ],
        caption: 'Подпись',
      },
    )
    expect(element.dataset.state).toBe('ready')
    expect(instance.save()).toEqual({
      items: [
        { media: 'a', width: 4, height: 3 },
        { media: 'b', width: 3, height: 4 },
      ],
      caption: 'Подпись',
    })
  })
})

describe('gallery in the post document', () => {
  it('keeps only uploaded pictures and leaves out a gallery with none', () => {
    const document = toPostDocument({
      blocks: [
        {
          id: 'g1',
          type: 'gallery',
          data: {
            items: [
              { media: 'a', width: 4, height: 3 },
              { media: '', width: 0, height: 0 },
              { media: 'b', width: 3, height: 4, url: 'x' },
            ],
            caption: 'Горы<script>x</script>',
          },
        },
        { id: 'g2', type: 'gallery', data: { items: [], caption: '' } },
      ],
    })
    expect(document.blocks).toEqual([
      {
        id: 'g1',
        type: 'gallery',
        data: {
          items: [
            { media: 'a', width: 4, height: 3 },
            { media: 'b', width: 3, height: 4 },
          ],
          caption: 'Горы',
        },
      },
    ])
    expect(isEmptyDocument(document)).toBe(false)
  })
})
