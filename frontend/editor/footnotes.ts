// Footnotes in the editor (E05-27, ADR-0152). «Сноска» on the floating panel puts a marker
// `<sup data-footnote="<id>"></sup>` after the selection and an entry for it in the «Источники» block at the end of the
// document, creating the block if there is none, and moves the caret into the entry's text. The marker shows its number
// by a CSS counter (BlockEditor.vue), so it is never text the author could edit; the block numbers its entries by the
// order of their first markers and flags an entry no marker points to — it goes on save, as on the server, and so does a
// marker without an entry (reconcileFootnotes). The block is not in the block menu: only the panel adds it.
import type {
  API,
  BlockAPI,
  BlockTool,
  BlockToolConstructorOptions,
  InlineTool,
  InlineToolConstructorOptions,
  SanitizerConfig,
} from '@editorjs/editorjs'
import { cleanInline, normalizeLink } from './inline'
import {
  footnoteEntries,
  footnotesMaxItems,
  markerIds,
  withoutMarkers,
  type FootnoteEntry,
} from '../utils/footnotes'
import { t } from '../i18n'

/** The type of the block in the document and the name of its tool. */
export const footnotesType = 'footnotes'

const icon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 7h9"/><path d="M4 12h9"/><path d="M4 17h6"/><path d="M17 4h2v5"/><path d="M16.5 9h3.5"/></svg>'

/** A new id for a footnote: a UUID, as the server checks (Footnotes.cs). */
export function newFootnoteId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const bytes = Array.from({ length: 16 }, () => Math.floor(Math.random() * 256))
  bytes[6] = (bytes[6]! & 0x0f) | 0x40
  bytes[8] = (bytes[8]! & 0x3f) | 0x80
  const hex = bytes.map((b) => b.toString(16).padStart(2, '0')).join('')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}

/** The address of a source as the server keeps it: an absolute http(s) link without a user name, or null. */
export function sourceUrl(input: string): string | null {
  const link = normalizeLink(input)
  if (!link || !/^https?:/i.test(link)) return null
  return new URL(link).username === '' ? link : null
}

/** The block of the footnotes in the editor, or null. */
function footnotesBlock(api: API): BlockAPI | null {
  for (let index = 0; index < api.blocks.getBlocksCount(); index++) {
    const block = api.blocks.getBlockByIndex(index)
    if (block?.name === footnotesType) return block
  }
  return null
}

/**
 * «Сноска»: a marker after the selection — after a link or a mention it ends in, never inside one — and its entry in
 * the «Источники» block; the caret goes to the entry's text.
 */
export class FootnoteTool implements InlineTool {
  static isInline = true
  static title = 'Footnote'
  static get sanitize(): SanitizerConfig {
    return { sup: { 'data-footnote': true } } as unknown as SanitizerConfig
  }

  private readonly api: API
  private button: HTMLButtonElement | null = null

  constructor({ api }: InlineToolConstructorOptions) {
    this.api = api
  }

  render(): HTMLElement {
    const button = document.createElement('button')
    button.type = 'button'
    button.classList.add('ce-inline-tool')
    button.innerHTML = icon
    button.dataset.tool = 'footnote'
    this.button = button
    return button
  }

  surround(range: Range | null) {
    if (!range) return
    const id = newFootnoteId()
    const at = range.cloneRange()
    at.collapse(false)
    const start = at.startContainer
    const link = (start instanceof Element ? start : start.parentElement)?.closest('a')
    if (link && link.closest('[contenteditable="true"]')) {
      at.setStartAfter(link)
      at.collapse(true)
    }
    const marker = document.createElement('sup')
    marker.setAttribute('data-footnote', id)
    at.insertNode(marker)
    const after = document.createRange()
    after.setStartAfter(marker)
    after.collapse(true)
    const selection = window.getSelection()
    selection?.removeAllRanges()
    selection?.addRange(after)
    this.api.inlineToolbar.close()
    addFootnote(this.api, id)
  }

  checkState(): boolean {
    this.button?.classList.remove('ce-inline-tool--active')
    return false
  }
}

/** Adds the entry of a new marker: to the «Источники» block, or in a new one at the end of the document. */
export function addFootnote(api: API, id: string) {
  const existing = footnotesBlock(api)
  if (existing) {
    existing.call('add', id as unknown as object)
    return
  }
  const block = api.blocks.insert(
    footnotesType,
    { items: [{ id, text: '', url: '' }] },
    undefined,
    api.blocks.getBlocksCount(),
    false,
  )
  block.call('focusEntry', id as unknown as object)
}

/** The data of the block: its entries in the order the author sees. */
export interface FootnotesData {
  items: FootnoteEntry[]
}

/** «Источники»: an entry per footnote — its number, its text with the inline tools, the address of its source. */
export class FootnotesTool implements BlockTool {
  // The entries are saved as they are; their text is cleaned by cleanInline (save, document.ts), their address checked.
  static get sanitize(): SanitizerConfig {
    return { items: true } as unknown as SanitizerConfig
  }

  // Enter in a field is the field's own: it does not split the block.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly readOnly: boolean
  private readonly initial: FootnoteEntry[]
  private element: HTMLElement | null = null
  private list: HTMLOListElement | null = null
  private observer: MutationObserver | null = null
  private scheduled = false

  constructor({ data, readOnly }: BlockToolConstructorOptions<Partial<FootnotesData>>) {
    this.readOnly = readOnly
    this.initial = Array.from(footnoteEntries(data ?? {}).values())
  }

  render(): HTMLElement {
    const element = document.createElement('div')
    element.classList.add('ce-footnotes')
    element.dataset.testid = 'editor-footnotes'
    const title = document.createElement('div')
    title.classList.add('ce-footnotes__title')
    title.textContent = t('editor.footnotesBlock')
    const list = document.createElement('ol')
    list.classList.add('ce-footnotes__list')
    element.append(title, list)
    this.element = element
    this.list = list
    for (const entry of this.initial) list.append(this.entry(entry))
    return element
  }

  rendered() {
    this.renumber()
    const root = this.element?.closest('.codex-editor')
    if (!root || this.readOnly) return
    // Markers come and go with the text: the numbers follow, once per frame.
    this.observer = new MutationObserver(() => this.schedule())
    this.observer.observe(root, { childList: true, subtree: true })
  }

  destroy() {
    this.observer?.disconnect()
  }

  /** Adds an entry for a new marker and moves the caret into its text (FootnoteTool). */
  add(id: string) {
    if (!this.list || this.list.children.length >= footnotesMaxItems) return
    this.list.append(this.entry({ id, text: '', url: '' }))
    this.renumber()
    this.focusEntry(id)
  }

  focusEntry(id: string) {
    requestAnimationFrame(() => {
      const field = this.list?.querySelector<HTMLElement>(`[data-id="${id}"] .ce-footnotes__text`)
      if (!field) return
      field.focus()
      field.scrollIntoView({ block: 'nearest' })
    })
  }

  private schedule() {
    if (this.scheduled) return
    this.scheduled = true
    requestAnimationFrame(() => {
      this.scheduled = false
      this.renumber()
    })
  }

  /** The ids of the markers of the editor's text, in reading order; this block's own fields hold none. */
  private markerOrder(): string[] {
    const root = this.element?.closest('.codex-editor') ?? this.element?.parentElement
    if (!root) return []
    const ids: string[] = []
    for (const marker of Array.from(root.querySelectorAll('sup[data-footnote]'))) {
      if (this.element?.contains(marker)) continue
      const id = (marker.getAttribute('data-footnote') ?? '').toLowerCase()
      if (!ids.includes(id)) ids.push(id)
    }
    return ids
  }

  /** Puts the entries in the order of their first markers, numbers them, and flags those no marker points to. */
  private renumber() {
    const list = this.list
    if (!list) return
    const order = this.markerOrder()
    const items = Array.from(list.children) as HTMLElement[]
    const rank = (item: HTMLElement) => {
      const at = order.indexOf(item.dataset.id ?? '')
      return at < 0 ? Number.MAX_SAFE_INTEGER : at
    }
    const sorted = [...items].sort((a, b) => rank(a) - rank(b))
    if (sorted.some((item, index) => item !== items[index])) list.append(...sorted)
    sorted.forEach((item, index) => {
      const used = rank(item) !== Number.MAX_SAFE_INTEGER
      const number = used ? String(index + 1) : '—'
      const label = item.querySelector<HTMLElement>('.ce-footnotes__number')!
      if (label.textContent !== number) label.textContent = number
      if (item.classList.contains('ce-footnotes__item--unused') !== !used)
        item.classList.toggle('ce-footnotes__item--unused', !used)
      const text = item.querySelector<HTMLElement>('.ce-footnotes__text')!
      const url = item.querySelector<HTMLInputElement>('.ce-footnotes__url')!
      const remove = item.querySelector<HTMLElement>('.ce-footnotes__remove')
      const textLabel = t('editor.footnoteText', { number })
      if (text.getAttribute('aria-label') !== textLabel) text.setAttribute('aria-label', textLabel)
      const urlLabel = t('editor.footnoteUrl', { number })
      if (url.getAttribute('aria-label') !== urlLabel) url.setAttribute('aria-label', urlLabel)
      const removeLabel = t('editor.footnoteRemove', { number })
      if (remove && remove.getAttribute('aria-label') !== removeLabel)
        remove.setAttribute('aria-label', removeLabel)
    })
  }

  private entry(entry: FootnoteEntry): HTMLLIElement {
    const item = document.createElement('li')
    item.classList.add('ce-footnotes__item')
    item.dataset.id = entry.id
    item.dataset.testid = 'editor-footnote'
    const number = document.createElement('span')
    number.classList.add('ce-footnotes__number')
    const body = document.createElement('div')
    body.classList.add('ce-footnotes__body')
    const text = document.createElement('div')
    text.classList.add('ce-footnotes__text')
    text.contentEditable = this.readOnly ? 'false' : 'true'
    text.dir = 'auto'
    text.dataset.placeholder = t('editor.footnotePlaceholder')
    text.innerHTML = withoutMarkers(entry.text)
    const url = document.createElement('input')
    url.type = 'url'
    url.inputMode = 'url'
    url.classList.add('ce-footnotes__url')
    url.placeholder = t('editor.footnoteUrlPlaceholder')
    url.value = entry.url
    url.readOnly = this.readOnly
    const error = document.createElement('div')
    error.classList.add('ce-footnotes__error')
    error.setAttribute('role', 'alert')
    url.addEventListener('change', () => {
      const value = url.value.trim()
      const valid = value === '' || sourceUrl(value) !== null
      error.textContent = valid ? '' : t('editor.footnoteUrlError')
      url.setAttribute('aria-invalid', String(!valid))
    })
    // Enter in the address does not make a new block.
    url.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') event.preventDefault()
      event.stopPropagation()
    })
    const unused = document.createElement('div')
    unused.classList.add('ce-footnotes__unused')
    unused.textContent = t('editor.footnoteUnused')
    body.append(text, url, error, unused)
    item.append(number, body)
    if (!this.readOnly) {
      const remove = document.createElement('button')
      remove.type = 'button'
      remove.classList.add('ce-footnotes__remove')
      remove.textContent = '×'
      remove.addEventListener('click', () => this.remove(entry.id))
      item.append(remove)
    }
    return item
  }

  /** Removes an entry and its markers from the text. */
  private remove(id: string) {
    const root = this.element?.closest('.codex-editor')
    root?.querySelectorAll(`sup[data-footnote="${id}"]`).forEach((marker) => marker.remove())
    this.list?.querySelector(`[data-id="${id}"]`)?.remove()
    this.renumber()
  }

  save(): FootnotesData {
    const items = Array.from(this.list?.children ?? []) as HTMLElement[]
    return {
      items: items.map((item) => ({
        id: item.dataset.id ?? '',
        text: withoutMarkers(
          cleanInline(item.querySelector<HTMLElement>('.ce-footnotes__text')?.innerHTML ?? ''),
        ),
        url: sourceUrl(item.querySelector<HTMLInputElement>('.ce-footnotes__url')?.value ?? '') ?? '',
      })),
    }
  }

  validate(): boolean {
    return true
  }
}

interface MarkedBlock {
  type: string
  data: Record<string, unknown>
}

/**
 * A document's footnotes put right, as the server does (Footnotes.cs, ADR-0152): a marker without an entry goes, an
 * entry no marker points to goes, the entries follow the order of their first markers, and the list is the last block —
 * or no block at all when nothing is left in it. Only the text fields hold markers: text, caption, a list's items.
 */
export function reconcileFootnotes<T extends MarkedBlock>(blocks: T[]): T[] {
  const list = blocks.find((block) => block.type === footnotesType)
  const entries = list ? footnoteEntries(list.data) : new Map<string, FootnoteEntry>()
  const order: string[] = []
  const keep = (html: string) => {
    for (const id of markerIds(html)) if (entries.has(id) && !order.includes(id)) order.push(id)
    return withoutMarkers(html, (id) => entries.has(id))
  }
  const result: T[] = []
  for (const block of blocks) {
    if (block === list) continue
    if (block.type === 'code' || block.type === 'formula') {
      result.push(block)
      continue
    }
    const data: Record<string, unknown> = { ...block.data }
    for (const field of ['text', 'caption'])
      if (typeof data[field] === 'string') data[field] = keep(data[field] as string)
    if (Array.isArray(data.items) && data.items.every((item) => typeof item === 'string'))
      data.items = (data.items as string[]).map(keep)
    result.push({ ...block, data })
  }
  if (list && order.length > 0) result.push({ ...list, data: { items: order.map((id) => entries.get(id)!) } })
  return result
}
