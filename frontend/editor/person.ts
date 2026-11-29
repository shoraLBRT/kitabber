// The «Персона» and «Число» blocks of the editor (E05-19, ADR-0159).
//
// «Персона» is a person's card: an optional round photo (an upload of the author, through the same upload as the
// «Фото» block), the name in plain text and a caption in inline HTML (who the person is), stored as
// `{ photo, name, caption }` under the type `person`; `photo` is the file id or '' for none. «Число» is a big value in
// plain text («42 %», «1,3 млн») and its caption, stored as `{ value, caption }` under the type `number`. The name and
// the value are plain `input`s, so no markup gets into them; the captions have the inline tools and the length of an
// image's caption. Enter goes from the first field to the caption and from the caption on to a text block after the
// card. A card without a name and a number without a value are left out of the saved document (document.ts).
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import {
  captionHtmlOf,
  imageMessages,
  limitCaption,
  previewOf,
  rememberPreview,
  type ImageUpload,
} from './image'
import { t } from '../i18n'

export interface PersonData {
  photo: string
  name: string
  caption: string
}

export interface NumberData {
  value: string
  caption: string
}

/** The longest name, in characters (Platform.Modules.Editor BlockSchemas.PersonNameMaxLength). */
export const personNameMaxLength = 100

/** The longest value of a number, in characters (BlockSchemas.NumberValueMaxLength). */
export const numberValueMaxLength = 24

export interface PersonToolConfig {
  upload: (file: File) => Promise<ImageUpload>
  /** A link to show a picked file before it is uploaded; the browser's object URL by default. */
  preview?: (file: File) => string
}

export const personMessages = {
  name: t('editor.personName'),
  caption: t('editor.personCaption'),
  choose: t('editor.personPhotoChoose'),
  replace: t('editor.personPhotoReplace'),
  remove: t('editor.personPhotoRemove'),
  uploading: imageMessages.uploading,
  value: t('editor.numberValue'),
  numberCaption: t('editor.numberCaption'),
} as const

const svg = (paths: string) =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${paths}</svg>`

/** Lucide (ISC, ADR-0011): circle-user-round and hash. */
export const personIcon = svg(
  '<path d="M18 20a6 6 0 0 0-12 0"/><circle cx="12" cy="10" r="4"/><circle cx="12" cy="12" r="10"/>',
)
export const numberIcon = svg(
  '<line x1="4" x2="20" y1="9" y2="9"/><line x1="4" x2="20" y1="15" y2="15"/><line x1="10" x2="8" y1="3" y2="21"/><line x1="16" x2="14" y1="3" y2="21"/>',
)

/** A plain text field as the server keeps it: runs of white space one space, the ends trimmed, within the limit. */
export function plainText(value: unknown, maxLength: number): string {
  return typeof value === 'string' ? value.replace(/\s+/g, ' ').trim().slice(0, maxLength) : ''
}

abstract class CardTool implements BlockTool {
  // Enter is the card's own (first field → caption → next block); Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  protected readonly api: API
  protected readonly block: BlockAPI | undefined
  protected readonly readOnly: boolean
  protected readonly element: HTMLElement
  protected readonly field: HTMLInputElement
  protected readonly caption: HTMLElement

  protected constructor(
    { api, block, readOnly }: BlockToolConstructorOptions,
    className: string,
    field: { label: string; maxLength: number; value: unknown },
    caption: { placeholder: string; html: unknown },
  ) {
    this.api = api
    this.block = block
    this.readOnly = readOnly
    this.element = document.createElement('div')
    this.element.classList.add(className)

    this.field = document.createElement('input')
    this.field.type = 'text'
    this.field.classList.add(`${className}__field`)
    this.field.placeholder = field.label
    this.field.setAttribute('aria-label', field.label)
    this.field.maxLength = field.maxLength
    this.field.dir = 'auto'
    this.field.value = plainText(field.value, field.maxLength)
    this.field.readOnly = readOnly
    // Editor.js would take a paste into the field for a paste into the document and split it into blocks.
    this.field.addEventListener('paste', (event) => event.stopPropagation())
    this.field.addEventListener('input', () => this.block?.dispatchChange())

    this.caption = document.createElement('div')
    this.caption.classList.add(`${className}__caption`)
    this.caption.dataset.placeholder = caption.placeholder
    this.caption.contentEditable = readOnly ? 'false' : 'true'
    this.caption.dir = 'auto'
    this.caption.innerHTML = typeof caption.html === 'string' ? caption.html : ''
    if (!readOnly) {
      limitCaption(this.caption)
      this.element.addEventListener('keydown', (event) => this.onKeydown(event))
    }
  }

  render(): HTMLElement {
    return this.element
  }

  abstract save(): PersonData | NumberData

  // An unfinished card is kept like an empty paragraph, so block indexes of the saved document match the editor's;
  // document.ts leaves it out.
  validate(): boolean {
    return true
  }

  protected captionHtml(): string {
    return captionHtmlOf(this.caption)
  }

  private onKeydown(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.isComposing) return
    const target = event.target as Node | null
    if (target === this.field) {
      event.preventDefault()
      event.stopPropagation()
      this.caption.focus()
      return
    }
    if (!target || !this.caption.contains(target)) return
    // The caption is one line: Enter (with or without Shift) goes on with text after the card.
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

type PhotoState = 'none' | 'uploading' | 'error' | 'ready'

export class PersonTool extends CardTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Person', icon: personIcon }
  }

  private readonly config: PersonToolConfig
  private readonly photoBox: HTMLElement
  private readonly picture: HTMLImageElement
  private readonly pick: HTMLButtonElement
  private readonly remove: HTMLButtonElement
  private readonly status: HTMLElement
  private readonly input: HTMLInputElement
  private photo: string
  private file: File | null = null

  constructor(options: BlockToolConstructorOptions<Partial<PersonData>, PersonToolConfig>) {
    const { data, config, readOnly } = options
    super(
      options as BlockToolConstructorOptions,
      'ce-person',
      { label: personMessages.name, maxLength: personNameMaxLength, value: data?.name },
      { placeholder: personMessages.caption, html: data?.caption },
    )
    this.config = config ?? { upload: async () => ({ status: 'error' }) }
    this.element.dataset.testid = 'person-block'
    this.photo = typeof data?.photo === 'string' ? data.photo : ''

    this.photoBox = document.createElement('div')
    this.photoBox.classList.add('ce-person__photo')
    this.photoBox.innerHTML = personIcon
    this.picture = document.createElement('img')
    this.picture.classList.add('ce-person__picture')
    this.picture.alt = ''
    this.photoBox.append(this.picture)

    this.input = document.createElement('input')
    this.input.type = 'file'
    this.input.accept = 'image/*'
    this.input.hidden = true
    this.input.dataset.testid = 'person-photo-input'
    this.input.addEventListener('change', () => {
      const file = this.input.files?.[0]
      this.input.value = ''
      if (file) void this.uploadFile(file)
    })
    this.pick = this.button('person-photo-choose', () => this.input.click())
    this.remove = this.button('person-photo-remove', () => this.removePhoto())
    this.remove.textContent = personMessages.remove
    this.status = document.createElement('p')
    this.status.classList.add('ce-person__status')

    const actions = document.createElement('div')
    actions.classList.add('ce-person__actions')
    actions.hidden = readOnly
    actions.append(this.pick, this.remove)
    const body = document.createElement('div')
    body.classList.add('ce-person__body')
    body.append(this.field, this.caption, actions, this.status, this.input)
    this.element.append(this.photoBox, body)
    this.show(this.photo ? 'ready' : 'none', this.photo ? previewOf(this.photo) : undefined)
  }

  save(): PersonData {
    return {
      photo: this.photo,
      name: plainText(this.field.value, personNameMaxLength),
      caption: this.captionHtml(),
    }
  }

  /** Shows `file` at once and uploads it as the photo; the name and the caption stay as they are. */
  async uploadFile(file: File): Promise<void> {
    this.file = file
    const url = (this.config.preview ?? URL.createObjectURL)(file)
    this.show('uploading', url)
    const outcome = await this.config.upload(file).catch((): ImageUpload => ({ status: 'error' }))
    if (this.file !== file) return
    if (outcome.status !== 'uploaded') return this.show('error', undefined, imageMessages[outcome.status])
    rememberPreview(outcome.media, url)
    this.photo = outcome.media
    this.show('ready', url)
    this.block?.dispatchChange()
  }

  private removePhoto() {
    this.file = null
    this.photo = ''
    this.show('none')
    this.block?.dispatchChange()
  }

  private show(state: PhotoState, url?: string, message = '') {
    this.element.dataset.state = state
    this.photoBox.setAttribute('aria-busy', state === 'uploading' ? 'true' : 'false')
    if (url) this.picture.src = url
    else this.picture.removeAttribute('src')
    this.picture.hidden = !url
    this.pick.textContent =
      this.photo || state === 'uploading' ? personMessages.replace : personMessages.choose
    this.remove.hidden = state !== 'ready'
    this.status.removeAttribute('role')
    this.status.textContent = state === 'uploading' ? personMessages.uploading : message
    if (state === 'error') this.status.setAttribute('role', 'alert')
    this.status.hidden = state !== 'uploading' && state !== 'error'
  }

  private button(testid: string, onClick: () => void): HTMLButtonElement {
    const button = document.createElement('button')
    button.type = 'button'
    button.classList.add('ce-person__button')
    button.dataset.testid = testid
    button.addEventListener('click', onClick)
    return button
  }
}

export class NumberTool extends CardTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Number', icon: numberIcon }
  }

  constructor(options: BlockToolConstructorOptions<Partial<NumberData>>) {
    const { data } = options
    super(
      options as BlockToolConstructorOptions,
      'ce-number',
      { label: personMessages.value, maxLength: numberValueMaxLength, value: data?.value },
      { placeholder: personMessages.numberCaption, html: data?.caption },
    )
    this.element.dataset.testid = 'number-block'
    this.element.append(this.field, this.caption)
  }

  save(): NumberData {
    return { value: plainText(this.field.value, numberValueMaxLength), caption: this.captionHtml() }
  }
}
