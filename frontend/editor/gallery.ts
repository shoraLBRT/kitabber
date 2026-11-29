// The «Галерея» block of the editor (E05-12, ADR-0133): several uploaded pictures in one block, in the order the author
// sets, with one caption. Pictures come in a batch: the file picker takes several files, each shows at once and uploads
// on its own with the flow of the «Фото» block (image.ts: the same upload, measuring and local previews), so one failed
// file leaves the others alone. Each picture has buttons to move it earlier or later and to remove it; the grid takes
// its rows from the count (utils/gallery-layout.ts, the same as the post page). At most galleryMaxItems pictures: the
// picker refuses the files past the limit with a message, and the server checks the limit again.
// States, on the figure as data-state: `empty` (a button that opens the picker; the picker opens by itself when the
// block is added from the menu), `uploading` (some picture is on its way), `error` (some picture failed, none is on its
// way) and `ready`; each picture has its own data-state too. Only uploaded pictures go into the saved document, and a
// gallery with none is left out (document.ts).
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import { t } from '../i18n'
import { galleryGrid, galleryMaxItems } from '../utils/gallery-layout'
import {
  captionHtmlOf,
  imageMessages,
  limitCaption,
  measureInBrowser,
  previewOf,
  rememberPreview,
  type ImageToolConfig,
  type ImageUpload,
} from './image'

export interface GalleryItem {
  media: string
  width: number
  height: number
}

export interface GalleryData {
  items: GalleryItem[]
  caption: string
}

export const galleryMessages = {
  add: t('editor.galleryAdd'),
  earlier: t('editor.galleryEarlier'),
  later: t('editor.galleryLater'),
  remove: t('editor.galleryRemove'),
  limit: t('editor.galleryLimit', { max: galleryMaxItems }),
} as const

const galleryIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="3" width="8" height="8" rx="1"/><rect x="13" y="3" width="8" height="8" rx="1"/><rect x="3" y="13" width="8" height="8" rx="1"/><rect x="13" y="13" width="8" height="8" rx="1"/></svg>'

type ItemState = 'uploading' | 'error' | 'ready'

interface Picture {
  key: number
  state: ItemState
  url?: string
  file?: File
  message?: string
  data?: GalleryItem
}

let nextKey = 0

export class GalleryTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Gallery', icon: galleryIcon }
  }

  // Enter in the caption goes on with a text block; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly config: ImageToolConfig
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly grid: HTMLElement
  private readonly notice: HTMLElement
  private readonly actions: HTMLElement
  private readonly caption: HTMLElement
  private readonly input: HTMLInputElement
  private pictures: Picture[] = []
  private started = false

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<GalleryData>, ImageToolConfig>) {
    this.api = api
    this.block = block
    this.config = config ?? { upload: async () => ({ status: 'error' }) }
    this.readOnly = readOnly
    this.element = document.createElement('figure')
    this.element.classList.add('ce-gallery')
    this.element.dataset.testid = 'gallery-block'
    this.element.contentEditable = 'false'

    this.grid = document.createElement('div')
    this.grid.classList.add('ce-gallery__grid')
    this.notice = document.createElement('p')
    this.notice.classList.add('ce-gallery__notice')
    this.notice.setAttribute('role', 'status')
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-gallery__actions')
    this.input = document.createElement('input')
    this.input.type = 'file'
    this.input.accept = 'image/*'
    this.input.multiple = true
    this.input.hidden = true
    this.input.dataset.testid = 'gallery-input'
    this.input.addEventListener('change', () => {
      const files = [...(this.input.files ?? [])]
      this.input.value = ''
      this.addFiles(files)
    })

    this.caption = document.createElement('figcaption')
    this.caption.classList.add('ce-gallery__caption')
    this.caption.dataset.placeholder = imageMessages.caption
    this.caption.contentEditable = readOnly ? 'false' : 'true'
    this.caption.dir = 'auto'
    this.caption.innerHTML = typeof data?.caption === 'string' ? data.caption : ''
    if (!readOnly) {
      limitCaption(this.caption)
      this.caption.addEventListener('keydown', (event) => this.onCaptionKeydown(event))
    }

    this.element.append(this.grid, this.notice, this.actions, this.input, this.caption)
    for (const item of Array.isArray(data?.items) ? data.items : []) {
      if (
        typeof item?.media === 'string' &&
        item.media &&
        Number(item.width) > 0 &&
        Number(item.height) > 0
      ) {
        const picture = { media: item.media, width: Number(item.width), height: Number(item.height) }
        this.pictures.push({ key: nextKey++, state: 'ready', url: previewOf(item.media), data: picture })
      }
    }
    this.pictures = this.pictures.slice(0, galleryMaxItems)
    this.notice.hidden = true
    this.draw()
  }

  render(): HTMLElement {
    return this.element
  }

  /** Added from the block menu: the file picker opens at once, unless pictures are already there. */
  rendered() {
    setTimeout(() => {
      if (!this.started && this.pictures.length === 0 && this.element.isConnected) this.input.click()
    }, 0)
  }

  save(): GalleryData {
    return {
      items: this.pictures.flatMap((picture) =>
        picture.state === 'ready' && picture.data ? [picture.data] : [],
      ),
      caption: captionHtmlOf(this.caption),
    }
  }

  // A gallery with no uploaded picture is kept in the editor; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  /**
   * Adds `files` after the pictures already there, as many as the limit leaves room for, and uploads them all at once;
   * the rest are refused with a message.
   */
  addFiles(files: readonly File[]) {
    this.started = true
    const room = galleryMaxItems - this.pictures.length
    const taken = files.slice(0, Math.max(0, room))
    this.notice.textContent = files.length > taken.length ? galleryMessages.limit : ''
    this.notice.hidden = this.notice.textContent === ''
    const added = taken.map((file): Picture => ({ key: nextKey++, state: 'uploading', file }))
    this.pictures.push(...added)
    this.draw()
    for (const picture of added) void this.upload(picture)
  }

  private async upload(picture: Picture) {
    const file = picture.file!
    picture.state = 'uploading'
    picture.message = undefined
    picture.url ??= (this.config.preview ?? URL.createObjectURL)(file)
    this.draw()
    const size = await (this.config.measure ?? measureInBrowser)(picture.url)
    if (!size) return this.fail(picture, imageMessages.unreadable)
    const outcome = await this.config.upload(file).catch((): ImageUpload => ({ status: 'error' }))
    if (!this.pictures.includes(picture)) return
    if (outcome.status !== 'uploaded') return this.fail(picture, imageMessages[outcome.status])
    rememberPreview(outcome.media, picture.url)
    picture.data = { media: outcome.media, ...size }
    picture.state = 'ready'
    this.draw()
    this.block?.dispatchChange()
  }

  private fail(picture: Picture, message: string) {
    picture.state = 'error'
    picture.message = message
    this.draw()
  }

  private move(picture: Picture, by: -1 | 1) {
    const from = this.pictures.indexOf(picture)
    const to = from + by
    if (from < 0 || to < 0 || to >= this.pictures.length) return
    ;[this.pictures[from], this.pictures[to]] = [this.pictures[to]!, this.pictures[from]!]
    this.draw()
    this.focusButton(picture, by < 0 ? 'gallery-earlier' : 'gallery-later')
    this.block?.dispatchChange()
  }

  private remove(picture: Picture) {
    this.pictures = this.pictures.filter((other) => other !== picture)
    this.notice.hidden = true
    this.draw()
    this.block?.dispatchChange()
  }

  // The moved picture keeps the focus on the button pressed, or on its other move button at an end of the gallery.
  private focusButton(picture: Picture, testid: string) {
    const item = this.grid.querySelector<HTMLElement>(`[data-key="${picture.key}"]`)
    const button =
      item?.querySelector<HTMLButtonElement>(`[data-testid="${testid}"]:not(:disabled)`) ??
      item?.querySelector<HTMLButtonElement>('[data-testid^="gallery-"]:not(:disabled)')
    button?.focus()
  }

  private draw() {
    const count = this.pictures.length
    const state =
      count === 0
        ? 'empty'
        : this.pictures.some((p) => p.state === 'uploading')
          ? 'uploading'
          : this.pictures.some((p) => p.state === 'error')
            ? 'error'
            : 'ready'
    this.element.dataset.state = state
    this.element.dataset.count = String(count)
    this.element.setAttribute('aria-busy', state === 'uploading' ? 'true' : 'false')

    this.grid.replaceChildren(
      ...galleryGrid(this.pictures).map((row) => {
        const line = document.createElement('div')
        line.classList.add('ce-gallery__row')
        line.dataset.size = String(row.length)
        line.append(...row.map((picture) => this.item(picture, this.pictures.indexOf(picture), count)))
        return line
      }),
    )
    this.grid.hidden = count === 0

    this.actions.replaceChildren()
    if (!this.readOnly && count < galleryMaxItems)
      this.actions.append(
        this.button(count === 0 ? imageMessages.choose : galleryMessages.add, 'gallery-add', () =>
          this.pick(),
        ),
      )
    this.actions.hidden = this.actions.childElementCount === 0
    this.caption.hidden = count === 0
  }

  private item(picture: Picture, index: number, count: number): HTMLElement {
    const item = document.createElement('div')
    item.classList.add('ce-gallery__item')
    item.dataset.testid = 'gallery-item'
    item.dataset.state = picture.state
    item.dataset.key = String(picture.key)
    item.setAttribute('role', 'group')
    item.setAttribute('aria-label', t('editor.galleryPicture', { number: index + 1, count }))

    const image = document.createElement('img')
    image.classList.add('ce-gallery__picture')
    image.alt = ''
    if (picture.url) image.src = picture.url
    if (picture.data) {
      image.width = picture.data.width
      image.height = picture.data.height
    }
    item.append(image)

    if (picture.state === 'uploading') {
      const status = document.createElement('p')
      status.classList.add('ce-gallery__status')
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', imageMessages.uploading)
      status.append(indicator)
      item.append(status)
    } else if (picture.state === 'error') {
      const status = document.createElement('p')
      status.classList.add('ce-gallery__status')
      status.setAttribute('role', 'alert')
      status.textContent = picture.message ?? imageMessages.error
      item.append(status)
    }

    if (this.readOnly) return item
    const tools = document.createElement('div')
    tools.classList.add('ce-gallery__tools')
    const earlier = this.button('←', 'gallery-earlier', () => this.move(picture, -1), galleryMessages.earlier)
    earlier.disabled = index === 0
    const later = this.button('→', 'gallery-later', () => this.move(picture, 1), galleryMessages.later)
    later.disabled = index === count - 1
    tools.append(earlier, later)
    if (picture.state === 'error' && picture.file && picture.message !== imageMessages.unreadable)
      tools.append(this.button('↻', 'gallery-retry', () => void this.upload(picture), imageMessages.retry))
    tools.append(this.button('×', 'gallery-remove', () => this.remove(picture), galleryMessages.remove))
    item.append(tools)
    return item
  }

  private button(label: string, testid: string, onClick: () => void, name?: string): HTMLButtonElement {
    const button = document.createElement('button')
    button.type = 'button'
    button.classList.add(name ? 'ce-gallery__tool' : 'ce-image__button')
    button.dataset.testid = testid
    button.textContent = label
    if (name) {
      button.setAttribute('aria-label', name)
      button.title = name
    }
    button.addEventListener('click', onClick)
    return button
  }

  private pick() {
    this.started = true
    this.input.click()
  }

  // The caption is one line: Enter goes on with a text block after the gallery.
  private onCaptionKeydown(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.isComposing) return
    event.preventDefault()
    event.stopPropagation()
    const index = this.block
      ? this.api.blocks.getBlockIndex(this.block.id)
      : this.api.blocks.getCurrentBlockIndex()
    if (index < 0) return
    this.api.blocks.insert('paragraph', { text: '' }, undefined, index + 1, true)
    this.api.caret.setToBlock(index + 1, 'start')
  }
}
