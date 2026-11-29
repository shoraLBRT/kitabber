// The «Аудио» and «Файл» blocks of the editor (E05-18, ADR-0158). Each holds one uploaded file, named by the id the
// media service gave (`media`); the server checks the type by content and the size (ADR-0030). The audio block plays
// its file in the browser's own player under a caption; the file block shows the file's name, size and type, as the
// post page does, and keeps the name and the size of the upload (the server refuses others on saving). States, on the
// block as data-state: `empty` (a button that opens the file picker; the picker opens by itself when the block is added
// from the menu), `uploading` (an indicator), `ready` and `error` (the reason, with «Повторить» when the same file can
// be sent again, «Заменить» and «Удалить»). A block without an uploaded file is left out of the saved document
// (document.ts).
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import { t } from '../i18n'
import {
  audioAccept,
  audioPath,
  fileAccept,
  fileLabelOf,
  fileSizeText,
  fileTypeOf,
} from '../utils/attachments'
import { captionHtmlOf, limitCaption } from './image'

export type AttachmentKind = 'audio' | 'file'

/** What uploading gave: the file's id, name and size, or why it failed (api/media.ts MediaUpload). */
export type AttachmentUpload =
  | { status: 'uploaded'; media: string; kind: string; name: string; size: number }
  | { status: 'unsupported' | 'too-large' | 'unauthorized' | 'error' }

export interface AttachmentToolConfig {
  upload: (file: File) => Promise<AttachmentUpload>
  /** The API origin the browser plays an audio file from (public.apiBase, '' behind the stand's proxy). */
  apiBase: string
}

export interface AudioData {
  media: string
  caption: string
}

export interface FileData {
  media: string
  name: string
  size: number
}

const messages = {
  audio: {
    choose: t('editor.audioChoose'),
    uploading: t('editor.audioUploading'),
    unsupported: t('editor.audioUnsupported'),
    'too-large': t('editor.audioTooLarge'),
    unauthorized: t('editor.audioUnauthorized'),
    error: t('editor.audioFailed'),
  },
  file: {
    choose: t('editor.fileChoose'),
    uploading: t('editor.fileUploading'),
    unsupported: t('editor.fileUnsupported'),
    'too-large': t('editor.fileTooLarge'),
    unauthorized: t('editor.fileUnauthorized'),
    error: t('editor.fileFailed'),
  },
} as const

const icon = (paths: string) =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${paths}</svg>`

const audioIcon = icon(
  '<path d="M9 18V5l12-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="18" cy="16" r="3"/>',
)
const fileIcon = icon(
  '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><path d="M14 2v6h6"/>',
)

type State = 'empty' | 'uploading' | 'ready' | 'error'

const noUpload: AttachmentToolConfig = { upload: async () => ({ status: 'error' }), apiBase: '' }

/** The part both blocks share: the picker, the upload and its states, the buttons. */
abstract class AttachmentTool implements BlockTool {
  // Enter in the caption goes on with a text block; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  protected readonly api: API
  protected readonly block: BlockAPI | undefined
  protected readonly config: AttachmentToolConfig
  protected readonly element: HTMLElement
  protected readonly body: HTMLElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private readonly input: HTMLInputElement
  protected media: string | null = null
  protected name = ''
  protected size = 0
  private file: File | null = null
  private started = false

  constructor(
    protected readonly kind: AttachmentKind,
    { api, block, config }: BlockToolConstructorOptions<object, AttachmentToolConfig>,
  ) {
    this.api = api
    this.block = block
    this.config = config ?? noUpload
    this.element = document.createElement(kind === 'audio' ? 'figure' : 'div')
    this.element.classList.add('ce-attachment', `ce-${kind}`)
    this.element.dataset.testid = `${kind}-block`
    this.element.contentEditable = 'false'
    this.body = document.createElement('div')
    this.body.classList.add('ce-attachment__body')
    this.status = document.createElement('div')
    this.status.classList.add('ce-attachment__status')
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-attachment__actions')
    this.input = document.createElement('input')
    this.input.type = 'file'
    this.input.accept = kind === 'audio' ? audioAccept : fileAccept
    this.input.hidden = true
    this.input.dataset.testid = `${kind}-input`
    this.input.addEventListener('change', () => {
      const file = this.input.files?.[0]
      this.input.value = ''
      if (file) void this.uploadFile(file)
    })
    this.element.append(this.body, this.status, this.actions, this.input)
  }

  render(): HTMLElement {
    return this.element
  }

  /** Added from the block menu: the file picker opens at once. */
  rendered() {
    setTimeout(() => {
      if (!this.started && !this.media && this.element.isConnected) this.input.click()
    }, 0)
  }

  // A block on its way or failed is kept like an empty paragraph; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  /** Uploads `file` into the block; called by the file picker. */
  async uploadFile(file: File): Promise<void> {
    this.started = true
    this.file = file
    this.media = null
    this.show('uploading')
    const outcome = await this.config.upload(file).catch((): AttachmentUpload => ({ status: 'error' }))
    if (this.file !== file) return
    if (outcome.status !== 'uploaded') return this.show('error', messages[this.kind][outcome.status])
    // A picture picked for an audio block is taken by the media service all the same, but is not this block's kind.
    if (outcome.kind !== this.kind) return this.show('error', messages[this.kind].unsupported)
    this.media = outcome.media
    this.name = outcome.name
    this.size = outcome.size
    this.show('ready')
    this.block?.dispatchChange()
  }

  /** Draws the uploaded file into `body`. */
  protected abstract drawReady(): void

  abstract save(): AudioData | FileData

  protected show(state: State, message = '') {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'uploading' ? 'true' : 'false')
    this.body.replaceChildren()
    if (state === 'ready') this.drawReady()
    this.body.hidden = state !== 'ready'

    this.status.replaceChildren()
    this.status.removeAttribute('role')
    if (state === 'uploading') {
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', messages[this.kind].uploading)
      this.status.append(indicator, messages[this.kind].uploading)
    } else if (state === 'error') {
      this.status.setAttribute('role', 'alert')
      this.status.textContent = message
    }
    this.status.hidden = state === 'ready' || state === 'empty'

    this.actions.replaceChildren()
    const text = messages[this.kind]
    if (state === 'empty')
      this.actions.append(this.button(text.choose, `${this.kind}-choose`, () => this.pick()))
    if (state === 'error') {
      const file = this.file
      if (file && message !== text.unsupported && message !== text['too-large'])
        this.actions.append(
          this.button(t('common.retry'), `${this.kind}-retry`, () => void this.uploadFile(file)),
        )
      this.actions.append(
        this.button(t('editor.videoReplace'), `${this.kind}-replace`, () => this.pick()),
        this.button(t('editor.videoRemove'), `${this.kind}-remove`, () => this.remove()),
      )
    }
    this.actions.hidden = this.actions.childElementCount === 0
  }

  private button(label: string, testid: string, onClick: () => void): HTMLButtonElement {
    const button = document.createElement('button')
    button.type = 'button'
    button.classList.add('ce-image__button')
    button.dataset.testid = testid
    button.textContent = label
    button.addEventListener('click', onClick)
    return button
  }

  private pick() {
    this.started = true
    this.input.click()
  }

  private remove() {
    const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (index >= 0) this.api.blocks.delete(index)
  }

  /** Shown again from saved data (a draft opened, undo): the file is already uploaded. */
  protected restore(media: unknown) {
    if (typeof media === 'string' && media) {
      this.media = media
      this.started = true
      this.show('ready')
    } else this.show('empty')
  }
}

/** «Аудио»: an uploaded audio file in the browser's own player, with a caption. */
export class AudioTool extends AttachmentTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Audio', icon: audioIcon }
  }

  private readonly caption: HTMLElement

  constructor(options: BlockToolConstructorOptions<Partial<AudioData>, AttachmentToolConfig>) {
    super('audio', options)
    const { data, readOnly } = options
    this.caption = document.createElement('figcaption')
    this.caption.classList.add('ce-attachment__caption')
    this.caption.dataset.placeholder = t('editor.imageCaption')
    this.caption.contentEditable = readOnly ? 'false' : 'true'
    this.caption.dir = 'auto'
    this.caption.innerHTML = typeof data?.caption === 'string' ? data.caption : ''
    if (!readOnly) {
      limitCaption(this.caption)
      this.caption.addEventListener('keydown', (event) => this.onCaptionKeydown(event))
    }
    this.element.append(this.caption)
    this.restore(data?.media)
  }

  save(): AudioData {
    return { media: this.media ?? '', caption: captionHtmlOf(this.caption) }
  }

  protected drawReady() {
    // Nothing is fetched until the author presses play: the player asks the API for byte ranges (ADR-0158).
    const player = document.createElement('audio')
    player.controls = true
    player.preload = 'none'
    player.src = `${this.config.apiBase}${audioPath(this.media ?? '')}`
    player.classList.add('ce-audio__player')
    player.dataset.testid = 'audio-player'
    player.setAttribute('aria-label', t('post.audio'))
    this.body.append(player)
  }

  protected override show(state: State, message = '') {
    super.show(state, message)
    if (this.caption) this.caption.hidden = state === 'empty'
  }

  // The caption is one line: Enter goes on with a text block after the audio.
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

/** «Файл»: an attached document or archive, shown with its name, size and type. */
export class FileTool extends AttachmentTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'File', icon: fileIcon }
  }

  constructor(options: BlockToolConstructorOptions<Partial<FileData>, AttachmentToolConfig>) {
    super('file', options)
    const { data } = options
    this.name = typeof data?.name === 'string' ? data.name : ''
    this.size = typeof data?.size === 'number' ? data.size : 0
    this.restore(data?.media)
  }

  save(): FileData {
    return { media: this.media ?? '', name: this.name, size: this.size }
  }

  protected drawReady() {
    const badge = document.createElement('span')
    badge.classList.add('ce-file__type')
    badge.dataset.type = fileTypeOf(this.name)
    badge.textContent = fileLabelOf(this.name)
    badge.setAttribute('aria-hidden', 'true')
    const name = document.createElement('span')
    name.classList.add('ce-file__name')
    name.dataset.testid = 'file-name'
    name.textContent = this.name || t('post.fileUnnamed')
    const size = document.createElement('span')
    size.classList.add('ce-file__size')
    size.dataset.testid = 'file-size'
    size.textContent = fileSizeText(this.size)
    this.body.append(badge, name, size)
  }
}
