// The callout, warning and spoiler blocks of the editor (E05-17, ADR-0147): one text field with the inline tools (bold,
// italic, marker, link) in a box of its own, stored as `{ text }` under the types `callout`, `warning` and `spoiler`.
// They differ only in the box: «Врезка» is an aside on the accent line, «Предупреждение» on the warning colour, and
// «Спойлер» a dashed box the reader opens by a click (components/post/NoteBlock.vue). In the editor the spoiler's text is
// always shown: the author writes it. Enter goes on with a text block after the box, Shift+Enter breaks the
// line; text converts to and from any of them.
import type {
  API,
  BlockAPI,
  BlockTool,
  BlockToolConstructorOptions,
  ConversionConfig,
  SanitizerConfig,
  ToolboxConfig,
} from '@editorjs/editorjs'
import { textTags } from './text'
import { t } from '../i18n'

export type NoteKind = 'callout' | 'warning' | 'spoiler'

export interface NoteData {
  text: string
}

const svg = (paths: string) =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${paths}</svg>`

/** Lucide (ISC, ADR-0011): info, triangle-alert and eye-off, as on the post page. */
export const noteIcons: Record<NoteKind, string> = {
  callout: svg('<circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>'),
  warning: svg(
    '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3"/><path d="M12 9v4"/><path d="M12 17h.01"/>',
  ),
  spoiler: svg(
    '<path d="M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49"/><path d="M14.084 14.158a3 3 0 0 1-4.242-4.242"/><path d="M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143"/><path d="m2 2 20 20"/>',
  ),
}

/** The block menu's names (translated by engine.ts) and the placeholders of the empty field. */
const titles: Record<NoteKind, string> = { callout: 'Callout', warning: 'Warning', spoiler: 'Spoiler' }

export const notePlaceholders: Record<NoteKind, string> = {
  callout: t('editor.calloutPlaceholder'),
  warning: t('editor.warningPlaceholder'),
  spoiler: t('editor.spoilerPlaceholder'),
}

/** A field with only `<br>` or spaces is empty: browsers leave a `<br>` in a field whose text was deleted. */
function fieldHtml(element: HTMLElement): string {
  const html = element.innerHTML
  const blank =
    html
      .replace(/<br\s*\/?>/gi, '')
      .replace(/&nbsp;/g, ' ')
      .trim() === ''
  return blank ? '' : html
}

abstract class NoteTool implements BlockTool {
  static get conversionConfig(): ConversionConfig {
    return { export: 'text', import: 'text' }
  }

  /** The same flat list of tags as the text block (text.ts), so converting text to a box and back keeps markup. */
  static get sanitize(): SanitizerConfig {
    return Object.fromEntries(
      Object.entries(textTags()).map(([tag, attributes]) => [tag, () => attributes]),
    ) as unknown as SanitizerConfig
  }

  // Enter is the box's own (leave it for a text block after it), so Editor.js does not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  protected abstract readonly kind: NoteKind
  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly readOnly: boolean
  private readonly html: string
  private field: HTMLElement | null = null

  constructor({ data, api, block, readOnly }: BlockToolConstructorOptions<Partial<NoteData>>) {
    this.api = api
    this.block = block
    this.readOnly = readOnly
    this.html = typeof data?.text === 'string' ? data.text : ''
  }

  render(): HTMLElement {
    const element = document.createElement('div')
    element.classList.add('ce-note', `ce-note--${this.kind}`)
    element.dataset.note = this.kind
    const icon = document.createElement('span')
    icon.classList.add('ce-note__icon')
    icon.innerHTML = noteIcons[this.kind]
    const field = document.createElement('div')
    field.classList.add('ce-note__text')
    field.dataset.placeholder = notePlaceholders[this.kind]
    field.contentEditable = this.readOnly ? 'false' : 'true'
    field.dir = 'auto'
    field.innerHTML = this.html
    element.append(icon, field)
    if (!this.readOnly) field.addEventListener('keydown', (event) => this.onKeydown(event))
    this.field = field
    return element
  }

  /** Enter goes on with an empty text block after the box; Shift+Enter is the browser's line break inside it. */
  private onKeydown(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return
    event.preventDefault()
    event.stopPropagation()
    const index = this.block
      ? this.api.blocks.getBlockIndex(this.block.id)
      : this.api.blocks.getCurrentBlockIndex()
    if (index < 0) return
    this.api.blocks.insert('paragraph', { text: '' }, undefined, index + 1, true)
    this.api.caret.setToBlock(index + 1, 'start')
    // As after Editor.js's own Enter: the «+» of the toolbar stands at the new block.
    this.api.toolbar.open()
  }

  save(element: HTMLElement): NoteData {
    const field = element.querySelector<HTMLElement>('.ce-note__text')
    return { text: field ? fieldHtml(field) : '' }
  }

  // An empty box is kept like an empty paragraph, so block indexes of the saved document match the editor's; the
  // document leaves it out (document.ts).
  validate(): boolean {
    return true
  }

  merge(data: NoteData) {
    if (!this.field) return
    const holder = document.createElement('div')
    holder.innerHTML = data.text.trim()
    this.field.append(...Array.from(holder.childNodes))
    this.field.normalize()
  }
}

export class CalloutTool extends NoteTool {
  protected readonly kind = 'callout'
  static get toolbox(): ToolboxConfig {
    return { title: titles.callout, icon: noteIcons.callout }
  }
}

export class WarningTool extends NoteTool {
  protected readonly kind = 'warning'
  static get toolbox(): ToolboxConfig {
    return { title: titles.warning, icon: noteIcons.warning }
  }
}

export class SpoilerTool extends NoteTool {
  protected readonly kind = 'spoiler'
  static get toolbox(): ToolboxConfig {
    return { title: titles.spoiler, icon: noteIcons.spoiler }
  }
}
