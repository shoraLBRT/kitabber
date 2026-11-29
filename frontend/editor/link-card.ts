// The «Ссылка-карточка» block of the editor (E05-13, ADR-0144): a link shown as a card with the page's title,
// description, site and picture. The author gives the link; the server reads the page and copies its picture as the
// author's upload (POST /link-cards), so the editor shows the card readers will get, and saving the post fills the
// block on the server once more — the title, description and picture of the saved block are never the client's. A
// link without a preview stays a plain address. States, on the figure as data-state: `empty` (the link field),
// `loading`, `card`, `plain` (the address with a note that it has no card) and `error` (the reason, with the link field
// to fix it). A block without a link is left out of the saved document (document.ts). A link of the «Эмбед» block that
// the server does not embed becomes this block (embed.ts).
//
// Editor.js names its inline link tool `link`, so this tool is `linkCard` in the editor and `link` in the document.
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import type { LinkCardData, LinkCardResolution } from '../api/link-cards'
import { t } from '../i18n'
import { linkHost } from '../utils/embeds'
import { previewOf, rememberPreview } from './image'

export interface LinkCardToolConfig {
  /** What the link becomes: a card, a plain address, or why neither. */
  resolve: (url: string) => Promise<LinkCardResolution>
}

/** The editor's way to the server: the site's BFF route (server/routes/bff/link-card.post.ts) with the person's session. */
export const bffLinkCardConfig: LinkCardToolConfig = {
  resolve: (url) =>
    $fetch<LinkCardResolution>('/bff/link-card', { method: 'POST', body: { url } }).catch(
      (): LinkCardResolution => ({ status: 'error' }),
    ),
}

export const linkCardMessages = {
  placeholder: t('editor.linkCardPlaceholder'),
  insert: t('editor.embedInsert'),
  loading: t('editor.linkCardLoading'),
  plain: t('editor.linkCardPlain'),
  replace: t('editor.videoReplace'),
  remove: t('editor.videoRemove'),
  retry: t('common.retry'),
  invalid: t('editor.embedInvalid'),
  unauthorized: t('editor.embedUnauthorized'),
  error: t('editor.linkCardFailed'),
} as const

const linkCardIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/></svg>'

type State = 'empty' | 'loading' | 'card' | 'plain' | 'error'

const empty: LinkCardData = { url: '', title: '', description: '', siteName: '', image: '' }

/** Data that is a card rather than a plain address: something besides the link to show. */
const isCard = (data: LinkCardData) =>
  data.title !== '' || data.description !== '' || data.siteName !== '' || data.image !== ''

export class LinkCardTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Link card', icon: linkCardIcon }
  }

  // Enter in the link field is handled here; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly config: LinkCardToolConfig
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly form: HTMLElement
  private readonly input: HTMLInputElement
  private readonly preview: HTMLElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private data: LinkCardData = { ...empty }
  private asked = ''

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<LinkCardData> & { resolve?: boolean }, LinkCardToolConfig>) {
    this.api = api
    this.block = block
    // Editor.js gives an empty object for a tool without a config: the site's own route then.
    this.config = typeof config?.resolve === 'function' ? config : bffLinkCardConfig
    this.readOnly = readOnly
    this.element = document.createElement('figure')
    this.element.classList.add('ce-embed', 'ce-link-card')
    this.element.dataset.testid = 'link-card-block'
    this.element.contentEditable = 'false'

    this.form = document.createElement('div')
    this.form.classList.add('ce-embed__form')
    this.input = document.createElement('input')
    this.input.type = 'url'
    this.input.classList.add('ce-embed__input')
    this.input.placeholder = linkCardMessages.placeholder
    this.input.setAttribute('aria-label', linkCardMessages.placeholder)
    this.input.dataset.testid = 'link-card-input'
    this.input.disabled = readOnly
    this.input.addEventListener('keydown', (event) => {
      if (event.key !== 'Enter' || event.isComposing) return
      event.preventDefault()
      event.stopPropagation()
      void this.submit()
    })
    // Editor.js would take a paste into the field for a paste into the document.
    this.input.addEventListener('paste', (event) => event.stopPropagation())
    const insert = this.button(linkCardMessages.insert, 'link-card-submit', () => void this.submit())
    insert.disabled = readOnly
    this.form.append(this.input, insert)

    this.preview = document.createElement('div')
    this.preview.classList.add('ce-link-card__preview')
    this.preview.dataset.testid = 'link-card-preview'
    this.status = document.createElement('div')
    this.status.classList.add('ce-embed__status')
    this.status.dataset.testid = 'link-card-status'
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-image__actions', 'ce-embed__actions')
    this.element.append(this.form, this.preview, this.status, this.actions)

    const url = typeof data?.url === 'string' ? data.url : ''
    const text = (value: unknown) => (typeof value === 'string' ? value : '')
    if (url !== '' && data?.resolve === true) {
      // A link the «Эмбед» block handed over: the server makes its card at once.
      this.input.value = url
      void this.submit()
    } else if (url !== '') {
      this.data = {
        url,
        title: text(data?.title),
        description: text(data?.description),
        siteName: text(data?.siteName),
        image: text(data?.image),
      }
      this.show(isCard(this.data) ? 'card' : 'plain')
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

  save(): LinkCardData {
    return { ...this.data }
  }

  validate(): boolean {
    return true
  }

  /** Asks the server for the card of the link in the field. */
  async submit(): Promise<void> {
    const url = this.input.value.trim()
    if (url === '') return this.input.focus()
    this.asked = url
    this.show('loading')
    const outcome = await this.config.resolve(url).catch((): LinkCardResolution => ({ status: 'error' }))
    if (this.asked !== url) return
    if (outcome.status === 'card') {
      this.data = { ...outcome.card }
      if (outcome.card.image !== '' && outcome.imageUrl) rememberPreview(outcome.card.image, outcome.imageUrl)
      this.show('card')
    } else if (outcome.status === 'plain') {
      this.data = { ...empty, url: outcome.url }
      this.show('plain')
    } else {
      this.data = { ...empty }
      this.show('error', linkCardMessages[outcome.status])
    }
    this.block?.dispatchChange()
  }

  private show(state: State, message = '') {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'loading' ? 'true' : 'false')
    this.form.hidden = state !== 'empty' && state !== 'error'

    this.preview.replaceChildren()
    if (state === 'card') this.preview.append(this.card())
    else if (state === 'plain') {
      const address = document.createElement('span')
      address.classList.add('ce-link-card__url')
      address.textContent = this.data.url
      this.preview.append(address)
    }
    this.preview.hidden = state !== 'card' && state !== 'plain'

    this.status.replaceChildren()
    this.status.removeAttribute('role')
    if (state === 'loading') {
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', linkCardMessages.loading)
      this.status.append(indicator, linkCardMessages.loading)
    } else if (state === 'error') {
      this.status.setAttribute('role', 'alert')
      this.status.textContent = message
    } else if (state === 'plain') {
      this.status.setAttribute('role', 'status')
      this.status.textContent = linkCardMessages.plain
    }
    this.status.hidden = this.status.childNodes.length === 0

    this.actions.replaceChildren()
    if (!this.readOnly) {
      if (state === 'error' && message === linkCardMessages.error)
        this.actions.append(this.button(linkCardMessages.retry, 'link-card-retry', () => void this.submit()))
      if (state === 'card' || state === 'plain')
        this.actions.append(this.button(linkCardMessages.replace, 'link-card-replace', () => this.replace()))
      if (state !== 'loading')
        this.actions.append(this.button(linkCardMessages.remove, 'link-card-remove', () => this.remove()))
    }
    this.actions.hidden = this.actions.childElementCount === 0
  }

  // The card as the post page draws it: the picture (the author's copy, never the site's), the site, the title and the
  // description. Text goes in as text: nothing from the page is markup.
  private card(): HTMLElement {
    const card = document.createElement('div')
    card.classList.add('ce-link-card__card')
    const picture = this.data.image !== '' ? previewOf(this.data.image) : undefined
    if (picture) {
      const image = document.createElement('img')
      image.classList.add('ce-link-card__image')
      image.src = picture
      image.alt = ''
      image.dataset.testid = 'link-card-image'
      card.append(image)
    }
    const text = document.createElement('div')
    text.classList.add('ce-link-card__text')
    const site = document.createElement('span')
    site.classList.add('ce-embed__service')
    site.textContent = this.data.siteName || linkHost(this.data.url)
    text.append(site)
    const title = document.createElement('span')
    title.classList.add('ce-embed__title')
    title.dir = 'auto'
    title.textContent = this.data.title || this.data.url
    text.append(title)
    if (this.data.description !== '') {
      const description = document.createElement('span')
      description.classList.add('ce-link-card__description')
      description.dir = 'auto'
      description.textContent = this.data.description
      text.append(description)
    }
    card.append(text)
    return card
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
    this.data = { ...empty }
    this.asked = ''
    this.show('empty')
    this.input.focus()
    this.block?.dispatchChange()
  }

  private remove() {
    const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (index >= 0) this.api.blocks.delete(index)
  }
}
