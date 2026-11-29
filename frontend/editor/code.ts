// The «Код» block of the editor (E05-15, ADR-0145): a monospace field for code and the picker of its language. The
// field is a `textarea`, so what the author types or pastes stays plain text exactly as it is: indentation, runs of
// spaces, tabs and blank lines, never markup. Long lines do not wrap and scroll inside the field; the field grows with
// its lines. Tab puts a tab character into the code (tab size 4, as on the post page); Escape and then Tab moves the
// focus on, so the keyboard never stays trapped. Enter breaks the line inside the code. The editor does not highlight:
// the post page does, lazily (components/post/CodeBlock.vue). A block of only white space is left out of the saved
// document (document.ts).
import type { BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import {
  codeLanguageName,
  codeLanguages,
  codeMaxLength,
  isCodeLanguage,
  type CodeLanguage,
} from '../utils/code-languages'
import { t } from '../i18n'

export interface CodeData {
  code: string
  language: CodeLanguage
}

export const codeMessages = {
  placeholder: t('editor.codePlaceholder'),
  language: t('editor.codeLanguage'),
  field: t('editor.codeField'),
} as const

/** The fewest lines the empty field shows. */
const minRows = 3

const codeIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="m10 10-2 2 2 2"/><path d="m14 10 2 2-2 2"/></svg>'

export class CodeTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Code', icon: codeIcon }
  }

  // Enter is a line break of the code; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly block: BlockAPI | undefined
  private readonly element: HTMLElement
  private readonly select: HTMLSelectElement
  private readonly input: HTMLTextAreaElement
  /** Escape was pressed: the next Tab moves the focus instead of typing a tab. */
  private released = false

  constructor({ data, block, readOnly }: BlockToolConstructorOptions<Partial<CodeData>>) {
    this.block = block
    this.element = document.createElement('figure')
    this.element.classList.add('ce-code')
    this.element.dataset.testid = 'code-block'
    this.element.contentEditable = 'false'

    this.select = document.createElement('select')
    this.select.classList.add('ce-code__language')
    this.select.dataset.testid = 'code-language-select'
    this.select.setAttribute('aria-label', codeMessages.language)
    this.select.disabled = readOnly
    for (const language of codeLanguages) {
      const option = document.createElement('option')
      option.value = language
      option.textContent = codeLanguageName(language)
      this.select.append(option)
    }
    this.select.value = isCodeLanguage(data?.language) ? data.language : 'plain'
    this.select.addEventListener('change', () => this.block?.dispatchChange())

    this.input = document.createElement('textarea')
    this.input.classList.add('ce-code__input')
    this.input.dataset.testid = 'code-input'
    this.input.placeholder = codeMessages.placeholder
    this.input.setAttribute('aria-label', codeMessages.field)
    this.input.wrap = 'off'
    this.input.spellcheck = false
    this.input.dir = 'ltr'
    this.input.maxLength = codeMaxLength
    this.input.setAttribute('autocapitalize', 'off')
    this.input.setAttribute('autocomplete', 'off')
    this.input.setAttribute('autocorrect', 'off')
    this.input.readOnly = readOnly
    this.input.value = typeof data?.code === 'string' ? data.code : ''
    this.fitRows()
    this.input.addEventListener('input', () => {
      this.released = false
      this.fitRows()
    })
    this.input.addEventListener('keydown', (event) => this.onKeydown(event))
    // Editor.js would take a paste into the field for a paste into the document and split it into blocks.
    this.input.addEventListener('paste', (event) => {
      event.stopPropagation()
      queueMicrotask(() => this.fitRows())
    })

    this.element.append(this.select, this.input)
  }

  render(): HTMLElement {
    return this.element
  }

  save(): CodeData {
    return {
      code: this.input.value,
      language: isCodeLanguage(this.select.value) ? this.select.value : 'plain',
    }
  }

  // An empty block stays in the editor; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  /** As many rows as the code has lines, at least minRows: the field grows instead of scrolling down. */
  private fitRows() {
    this.input.rows = Math.max(minRows, this.input.value.split('\n').length)
  }

  private onKeydown(event: KeyboardEvent) {
    if (event.isComposing) return
    if (event.key === 'Escape') {
      this.released = true
      return
    }
    if (event.key === 'Tab' && !event.shiftKey && !event.ctrlKey && !event.metaKey && !event.altKey) {
      if (this.released || this.input.readOnly) return
      event.preventDefault()
      event.stopPropagation()
      this.input.setRangeText('\t', this.input.selectionStart, this.input.selectionEnd, 'end')
      this.input.dispatchEvent(new Event('input', { bubbles: true }))
      return
    }
    // Inside the code these keys edit the text; Editor.js must not take them for moving or removing blocks.
    if (
      event.key === 'Enter' ||
      ((event.key === 'Backspace' || event.key === 'Delete') && this.input.value !== '')
    ) {
      event.stopPropagation()
    }
  }
}
