// The «Эмбед» block of the editor (E05-14, ADR-0140): the content of an outside service by its link. The author pastes
// a link into the block (or pastes a link of a known service into the text, which makes the block); the server says
// whether the link is on its allow list (YouTube, RuTube, VK Видео, Telegram, Vimeo) and gives the service and the
// content's id, which is all the block keeps with the canonical link and the title. A link off the list becomes a
// «Ссылка-карточка» block in its place (link-card.ts, ADR-0144); the `card` state is left for embeds saved as cards
// before it. States, on the figure as data-state: `empty` (the link field), `loading`, `embed` (the
// service and the title: the editor never loads the service's player), `card` (with a note that the service cannot be
// embedded) and `error` (the reason, with the link field to fix it). A block without a link is left out of the saved
// document (document.ts).
import type {
  API,
  BlockAPI,
  BlockTool,
  BlockToolConstructorOptions,
  PasteEvent,
  ToolboxConfig,
} from '@editorjs/editorjs'
import type { EmbedResolution } from '../api/embeds'
import { t } from '../i18n'
import { embedServiceOf, linkHost } from '../utils/embeds'
import { captionHtmlOf, limitCaption } from './image'
import { ownPostIdOf } from './embedded-post'

export interface EmbedData {
  service: string
  id: string
  url: string
  title: string
  caption: string
}

export interface EmbedToolConfig {
  /** What the link becomes: an embed, a card, or why neither. */
  resolve: (url: string) => Promise<EmbedResolution>
}

/** The editor's way to the server: the site's BFF route (server/routes/bff/embed.get.ts) with the person's session. */
export const bffEmbedConfig: EmbedToolConfig = {
  resolve: (url) =>
    $fetch<EmbedResolution>('/bff/embed', { query: { url } }).catch((): EmbedResolution => ({
      status: 'error',
    })),
}

export const embedMessages = {
  placeholder: t('editor.embedPlaceholder'),
  insert: t('editor.embedInsert'),
  loading: t('editor.embedLoading'),
  replace: t('editor.videoReplace'),
  remove: t('editor.videoRemove'),
  retry: t('common.retry'),
  caption: t('editor.imageCaption'),
  card: t('editor.embedCard'),
  later: t('editor.embedLater'),
  invalid: t('editor.embedInvalid'),
  unauthorized: t('editor.embedUnauthorized'),
  error: t('editor.embedFailed'),
} as const

const embedIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m16 18 6-6-6-6"/><path d="m8 6-6 6 6 6"/></svg>'

/**
 * The links pasted into the text that become an embed block: the hosts of the allow list. The server still decides;
 * a link of such a host it does not embed (a profile, a private chat) becomes a card.
 */
export const embedPastePattern =
  /^https?:\/\/(?:www\.|m\.)?(?:youtube\.com|youtu\.be|rutube\.ru|vk\.com|vk\.ru|vkvideo\.ru|t\.me|vimeo\.com)\/\S+$/i

type State = 'empty' | 'loading' | 'embed' | 'card' | 'error'

export class EmbedTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Embed', icon: embedIcon }
  }

  static get pasteConfig() {
    return { patterns: { embed: embedPastePattern } }
  }

  // Enter in the link field or the caption is handled here; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly config: EmbedToolConfig
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly form: HTMLElement
  private readonly input: HTMLInputElement
  private readonly preview: HTMLElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private readonly caption: HTMLElement
  private data: Omit<EmbedData, 'caption'> = { service: '', id: '', url: '', title: '' }
  private asked = ''

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<EmbedData>, EmbedToolConfig>) {
    this.api = api
    this.block = block
    // Editor.js gives an empty object for a tool without a config: the site's own route then.
    this.config = typeof config?.resolve === 'function' ? config : bffEmbedConfig
    this.readOnly = readOnly
    this.element = document.createElement('figure')
    this.element.classList.add('ce-embed')
    this.element.dataset.testid = 'embed-block'
    this.element.contentEditable = 'false'

    this.form = document.createElement('div')
    this.form.classList.add('ce-embed__form')
    this.input = document.createElement('input')
    this.input.type = 'url'
    this.input.classList.add('ce-embed__input')
    this.input.placeholder = embedMessages.placeholder
    this.input.setAttribute('aria-label', embedMessages.placeholder)
    this.input.dataset.testid = 'embed-input'
    this.input.disabled = readOnly
    this.input.addEventListener('keydown', (event) => {
      if (event.key !== 'Enter' || event.isComposing) return
      event.preventDefault()
      event.stopPropagation()
      void this.submit()
    })
    // Editor.js would take a paste into the field for a paste into the document.
    this.input.addEventListener('paste', (event) => event.stopPropagation())
    const insert = this.button(embedMessages.insert, 'embed-submit', () => void this.submit())
    insert.disabled = readOnly
    this.form.append(this.input, insert)

    this.preview = document.createElement('div')
    this.preview.classList.add('ce-embed__preview')
    this.preview.dataset.testid = 'embed-preview'
    this.status = document.createElement('div')
    this.status.classList.add('ce-embed__status')
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-image__actions', 'ce-embed__actions')

    this.caption = document.createElement('figcaption')
    this.caption.classList.add('ce-embed__caption')
    this.caption.dataset.placeholder = embedMessages.caption
    this.caption.contentEditable = readOnly ? 'false' : 'true'
    this.caption.dir = 'auto'
    this.caption.innerHTML = typeof data?.caption === 'string' ? data.caption : ''
    if (!readOnly) {
      limitCaption(this.caption)
      this.caption.addEventListener('keydown', (event) => this.onCaptionKeydown(event))
    }

    this.element.append(this.form, this.preview, this.status, this.actions, this.caption)
    const service = typeof data?.service === 'string' ? data.service : ''
    const url = typeof data?.url === 'string' ? data.url : ''
    if (service && url) {
      this.data = {
        service,
        id: typeof data?.id === 'string' ? data.id : '',
        url,
        title: typeof data?.title === 'string' ? data.title : '',
      }
      this.show(service === 'link' ? 'card' : 'embed')
    } else this.show('empty')
  }

  render(): HTMLElement {
    return this.element
  }

  /** Added from the block menu: the link field takes the caret. */
  rendered() {
    setTimeout(() => {
      if (this.element.dataset.state === 'empty' && this.element.isConnected && !this.readOnly)
        this.input.focus()
    }, 0)
  }

  save(): EmbedData {
    return { ...this.data, caption: captionHtmlOf(this.caption) }
  }

  validate(): boolean {
    return true
  }

  /** A link of a known service pasted into the text (pasteConfig): the block asks the server about it at once. */
  onPaste(event: PasteEvent) {
    const detail = event.detail as { data?: unknown }
    if (typeof detail.data !== 'string') return
    this.input.value = detail.data
    void this.submit()
  }

  /** Asks the server what the link in the field becomes. */
  async submit(): Promise<void> {
    const url = this.input.value.trim()
    if (url === '') return this.input.focus()
    // A post of this site is a «Встроенный пост» in this block's place (ADR-0160): the server never reads its own pages.
    const own = ownPostIdOf(url)
    const at = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (own && at >= 0) {
      this.api.blocks.insert('embeddedPost', { post: own }, undefined, at, true, true)
      return
    }
    this.asked = url
    this.show('loading')
    const outcome = await this.config.resolve(url).catch((): EmbedResolution => ({ status: 'error' }))
    if (this.asked !== url) return
    if (outcome.status === 'embed') {
      this.data = { service: outcome.service, id: outcome.id, url: outcome.url, title: outcome.title }
      this.show('embed')
    } else if (outcome.status === 'card') {
      // A link the server does not embed becomes a «Ссылка-карточка» block in this one's place (ADR-0144), which asks
      // the server for its card; the embed's own card is only read from documents saved before.
      const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
      if (index >= 0) {
        this.api.blocks.insert('linkCard', { url: outcome.url, resolve: true }, undefined, index, true, true)
        return
      }
      this.data = { service: 'link', id: '', url: outcome.url, title: outcome.title }
      this.show('card')
    } else {
      this.data = { service: '', id: '', url: '', title: '' }
      this.show('error', embedMessages[outcome.status])
    }
    this.block?.dispatchChange()
  }

  private show(state: State, message = '') {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'loading' ? 'true' : 'false')
    this.form.hidden = state !== 'empty' && state !== 'error'

    this.preview.replaceChildren()
    const service = embedServiceOf(this.data.service)
    if (state === 'embed' || state === 'card') {
      const name = document.createElement('span')
      name.classList.add('ce-embed__service')
      name.textContent = state === 'embed' && service ? service.name : linkHost(this.data.url)
      const title = document.createElement('span')
      title.classList.add('ce-embed__title')
      title.dir = 'auto'
      title.textContent = this.data.title || this.data.url
      this.preview.append(name, title)
    }
    this.preview.hidden = state !== 'embed' && state !== 'card'

    this.status.replaceChildren()
    this.status.removeAttribute('role')
    if (state === 'loading') {
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', embedMessages.loading)
      this.status.append(indicator, embedMessages.loading)
    } else if (state === 'error') {
      this.status.setAttribute('role', 'alert')
      this.status.textContent = message
    } else if (state === 'card') {
      this.status.setAttribute('role', 'status')
      this.status.textContent = embedMessages.card
    } else if (state === 'embed') this.status.textContent = embedMessages.later
    this.status.hidden = state === 'empty'
    this.status.dataset.testid = 'embed-status'

    this.actions.replaceChildren()
    if (!this.readOnly) {
      if (state === 'error' && message === embedMessages.error)
        this.actions.append(this.button(embedMessages.retry, 'embed-retry', () => void this.submit()))
      if (state === 'embed' || state === 'card')
        this.actions.append(this.button(embedMessages.replace, 'embed-replace', () => this.replace()))
      if (state !== 'loading')
        this.actions.append(this.button(embedMessages.remove, 'embed-remove', () => this.remove()))
    }
    this.actions.hidden = this.actions.childElementCount === 0
    this.caption.hidden = state !== 'embed' && state !== 'card'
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

  private replace() {
    this.input.value = this.data.url
    this.data = { service: '', id: '', url: '', title: '' }
    this.asked = ''
    this.show('empty')
    this.input.focus()
    this.block?.dispatchChange()
  }

  private remove() {
    const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (index >= 0) this.api.blocks.delete(index)
  }

  // The caption is one line: Enter goes on with a text block after the embed.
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
