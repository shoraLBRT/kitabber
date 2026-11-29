// The «Встроенный пост» block of the editor (E05-20, ADR-0160): a card of another post of the platform. The block is
// made by pasting the address of a post of this site into the text (or into the «Эмбед» block's field, embed.ts); it
// keeps only the post's id. The editor shows the post as the author may see it now, asked of the site's own route
// (server/routes/bff/post.get.ts), never of the site's pages; readers get the card the server draws for each of them.
// States, on the figure as data-state: `loading`, `shown` (the title and the blog), `deleted`, `unpublished`, `hidden`
// (a post the author may not see) and `error`. It is not in the block menu: an address is all it takes.
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, PasteEvent } from '@editorjs/editorjs'
import type { PostLookup } from '../api/posts'
import { t } from '../i18n'

export interface EmbeddedPostData {
  post: string
}

export interface EmbeddedPostToolConfig {
  /** The post by its id, as the person may see it now. */
  look: (id: string) => Promise<PostLookup>
}

/** The editor's way to the server: the post page's own route with the person's session. */
export const bffEmbeddedPostConfig: EmbeddedPostToolConfig = {
  look: (id) =>
    $fetch<PostLookup>('/bff/post', { query: { post: id } }).catch((): PostLookup => ({ status: 'error' })),
}

export const embeddedPostMessages = {
  label: t('editor.embeddedPostBlock'),
  loading: t('editor.embeddedPostLoading'),
  untitled: t('post.embeddedUntitled'),
  deleted: t('post.embeddedDeleted'),
  unpublished: t('post.embeddedUnpublished'),
  hidden: t('post.embeddedHidden'),
  error: t('editor.embeddedPostFailed'),
  retry: t('common.retry'),
  remove: t('editor.videoRemove'),
} as const

/** A post id in its canonical form (ADR-0041). */
export const postIdPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const uuid = '[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}'
const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&')

/**
 * The addresses of the posts of `origins` (ADR-0041: `/<blog>/<id>-<slug>`, the id ends the path): the id is the
 * capture. A query or a fragment after the address is allowed.
 */
export function ownPostPattern(origins: readonly string[]): RegExp {
  const hosts = origins.filter((o) => /^https?:\/\/[^/]+$/i.test(o)).map(escape)
  // No origin: a pattern that matches nothing.
  if (hosts.length === 0) return /(?!)/
  return new RegExp(`^(?:${hosts.join('|')})(?:/[^/?#\\s]+)+/(${uuid})(?:-[^/?#\\s]*)?/?(?:[?#]\\S*)?$`, 'i')
}

/** The site's own origin: the page the editor runs in. */
const pageOrigins = (): string[] => (typeof window === 'undefined' ? [] : [window.location.origin])

/** The id of a post of this site that `text` is the address of; `null` for anything else. */
export function ownPostIdOf(text: string, origins: readonly string[] = pageOrigins()): string | null {
  return ownPostPattern(origins).exec(text.trim())?.[1]?.toLowerCase() ?? null
}

type State = 'loading' | 'shown' | 'deleted' | 'unpublished' | 'hidden' | 'error'

export class EmbeddedPostTool implements BlockTool {
  static get pasteConfig() {
    return { patterns: { embeddedPost: ownPostPattern(pageOrigins()) } }
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly config: EmbeddedPostToolConfig
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly card: HTMLElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private post = ''
  private asked = 0

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<EmbeddedPostData>, EmbeddedPostToolConfig>) {
    this.api = api
    this.block = block
    this.config = typeof config?.look === 'function' ? config : bffEmbeddedPostConfig
    this.readOnly = readOnly
    this.element = document.createElement('figure')
    this.element.classList.add('ce-embedded-post')
    this.element.dataset.testid = 'embedded-post-block'
    this.element.contentEditable = 'false'
    this.element.setAttribute('aria-label', embeddedPostMessages.label)
    this.card = document.createElement('div')
    this.card.classList.add('ce-embedded-post__card')
    this.card.dataset.testid = 'embedded-post-card'
    this.status = document.createElement('div')
    this.status.classList.add('ce-embed__status')
    this.status.dataset.testid = 'embedded-post-status'
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-image__actions')
    this.element.append(this.card, this.status, this.actions)
    const post = typeof data?.post === 'string' ? data.post : ''
    if (postIdPattern.test(post)) void this.load(post.toLowerCase())
    // Made by a paste: onPaste names the post next.
    else this.show('loading')
  }

  render(): HTMLElement {
    return this.element
  }

  save(): EmbeddedPostData {
    return { post: this.post }
  }

  validate(): boolean {
    return this.post !== ''
  }

  /** The address of a post of this site pasted into the text (pasteConfig): the block asks about the post at once. */
  onPaste(event: PasteEvent) {
    const detail = event.detail as { data?: unknown }
    const id = typeof detail.data === 'string' ? ownPostIdOf(detail.data) : null
    if (id) void this.load(id)
  }

  /** Shows the post `id` as the author may see it now. */
  async load(id: string): Promise<void> {
    this.post = id
    const asked = ++this.asked
    this.show('loading')
    const found = await this.config.look(id).catch((): PostLookup => ({ status: 'error' }))
    if (asked !== this.asked) return
    if (found.status === 'found') this.show('shown', found)
    else if (found.status === 'not-found') this.show('deleted')
    else if (found.status === 'gone') this.show('unpublished')
    else if (found.status === 'sign-in') this.show('hidden')
    else this.show('error')
    this.block?.dispatchChange()
  }

  private show(state: State, found?: Extract<PostLookup, { status: 'found' }>) {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'loading' ? 'true' : 'false')
    this.card.replaceChildren()
    if (found) {
      const blog = document.createElement('span')
      blog.classList.add('ce-embed__service')
      blog.dir = 'auto'
      blog.textContent = found.author?.name ?? found.blog.name ?? ''
      const title = document.createElement('span')
      title.classList.add('ce-embed__title')
      title.dir = 'auto'
      title.dataset.testid = 'embedded-post-title'
      title.textContent = found.post.title || embeddedPostMessages.untitled
      this.card.append(blog, title)
    }
    this.card.hidden = !found

    this.status.replaceChildren()
    this.status.removeAttribute('role')
    if (state === 'loading') {
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', embeddedPostMessages.loading)
      this.status.append(indicator, embeddedPostMessages.loading)
    } else if (state === 'error') {
      this.status.setAttribute('role', 'alert')
      this.status.textContent = embeddedPostMessages.error
    } else if (state !== 'shown') {
      this.status.setAttribute('role', 'status')
      this.status.textContent = embeddedPostMessages[state]
    }
    this.status.hidden = state === 'shown'

    this.actions.replaceChildren()
    if (!this.readOnly) {
      if (state === 'error' && this.post !== '')
        this.actions.append(
          this.button(embeddedPostMessages.retry, 'embedded-post-retry', () => void this.load(this.post)),
        )
      if (state !== 'loading')
        this.actions.append(
          this.button(embeddedPostMessages.remove, 'embedded-post-remove', () => this.remove()),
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

  private remove() {
    const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (index >= 0) this.api.blocks.delete(index)
  }
}
