// The «Формула» block of the editor (E05-26, ADR-0151): a monospace field for the LaTeX source and its live preview
// under it. The field is a `textarea`, so the source stays plain text exactly as typed. While the author types, the
// preview is drawn again after a short pause by the site's server (server/routes/bff/formula.post.ts), with the very
// function that draws the post page (utils/formula-render.ts), so the preview is what readers will see and KaTeX never
// reaches a browser, not even the author's. A source that does not parse shows KaTeX's message under the field instead
// of a drawing. Enter breaks the line inside the source; a block of only white space is left out of the saved document
// (document.ts).
import type { BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import { formulaMaxLength, formulasMaxCount, formulasMaxTotal, type FormulaRender } from '../utils/formula'
import { t } from '../i18n'

export interface FormulaData {
  latex: string
}

export interface FormulaToolConfig {
  /** The drawing of a source: MathML or KaTeX's message; rejects when the server could not be reached. */
  render: (latex: string) => Promise<FormulaRender>
}

/** The editor's way to the drawing: the site's BFF route with the person's session. */
export const bffFormulaConfig: FormulaToolConfig = {
  render: (latex) => $fetch<FormulaRender>('/bff/formula', { method: 'POST', body: { latex } }),
}

export const formulaMessages = {
  placeholder: t('editor.formulaPlaceholder'),
  field: t('editor.formulaField'),
  preview: t('editor.formulaPreview'),
  empty: t('editor.formulaEmpty'),
  previewFailed: t('editor.formulaPreviewFailed'),
  limit: t('editor.formulaLimit', { count: formulasMaxCount, total: formulasMaxTotal }),
} as const

/** The pause after the last keystroke before the preview is drawn again, in milliseconds. */
export const formulaPreviewDelay = 250

const minRows = 2

const inputClass = 'ce-formula__input'

/** True when the document's formula blocks up to and with this field are over its limits (FormulaBlocks.cs). */
function isOverLimit(input: HTMLTextAreaElement): boolean {
  let count = 0
  let length = 0
  const fields = input.closest('.codex-editor')?.querySelectorAll<HTMLTextAreaElement>(`.${inputClass}`) ?? []
  for (const field of fields) {
    // An empty block is not saved (document.ts).
    if (field.value.trim() !== '') {
      count += 1
      length += field.value.length
    }
    if (field === input) break
  }
  return count > formulasMaxCount || length > formulasMaxTotal
}

const formulaIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M18 5H7l5 7-5 7h11"/></svg>'

export class FormulaTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Formula', icon: formulaIcon }
  }

  // Enter is a line break of the source; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly config: FormulaToolConfig
  private readonly element: HTMLElement
  private readonly input: HTMLTextAreaElement
  private readonly preview: HTMLElement
  private readonly error: HTMLElement
  private timer: ReturnType<typeof setTimeout> | undefined
  /** The drawing of the latest source: an older one finishing late is dropped. */
  private drawing = 0
  /** The drawing in progress (tests wait on it). */
  previewReady: Promise<void> = Promise.resolve()

  constructor({
    data,
    readOnly,
    config,
  }: BlockToolConstructorOptions<Partial<FormulaData>, FormulaToolConfig>) {
    this.config = config?.render ? config : bffFormulaConfig
    this.element = document.createElement('figure')
    this.element.classList.add('ce-formula')
    this.element.dataset.testid = 'formula-block'
    this.element.contentEditable = 'false'

    this.input = document.createElement('textarea')
    this.input.classList.add(inputClass)
    this.input.dataset.testid = 'formula-input'
    this.input.placeholder = formulaMessages.placeholder
    this.input.setAttribute('aria-label', formulaMessages.field)
    this.input.spellcheck = false
    this.input.dir = 'ltr'
    this.input.maxLength = formulaMaxLength
    this.input.setAttribute('autocapitalize', 'off')
    this.input.setAttribute('autocomplete', 'off')
    this.input.setAttribute('autocorrect', 'off')
    this.input.readOnly = readOnly
    this.input.value = typeof data?.latex === 'string' ? data.latex : ''
    this.fitRows()

    this.preview = document.createElement('div')
    this.preview.classList.add('ce-formula__preview')
    this.preview.dataset.testid = 'formula-preview'
    this.preview.dir = 'ltr'
    this.preview.setAttribute('role', 'img')
    this.preview.setAttribute('aria-label', formulaMessages.preview)

    this.error = document.createElement('p')
    this.error.classList.add('ce-formula__error')
    this.error.dataset.testid = 'formula-error'
    this.error.setAttribute('role', 'status')
    this.error.hidden = true

    this.input.addEventListener('input', () => {
      this.fitRows()
      this.schedule()
    })
    this.input.addEventListener('keydown', (event) => this.onKeydown(event))
    // Another block may have gone meanwhile, and with it the reason of the error.
    this.input.addEventListener('focus', () => {
      if (this.error.textContent === formulaMessages.limit) this.schedule()
    })
    // Editor.js would take a paste into the field for a paste into the document and split it into blocks.
    this.input.addEventListener('paste', (event) => {
      event.stopPropagation()
      queueMicrotask(() => this.fitRows())
    })

    this.element.append(this.input, this.preview, this.error)
    this.draw()
  }

  render(): HTMLElement {
    return this.element
  }

  /** Editor.js put the block into the document: only now its neighbours count towards the limits. */
  rendered() {
    if (isOverLimit(this.input)) this.draw()
  }

  save(): FormulaData {
    return { latex: this.input.value }
  }

  // An empty block stays in the editor; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  destroy() {
    clearTimeout(this.timer)
    this.drawing++
  }

  private schedule() {
    clearTimeout(this.timer)
    this.timer = setTimeout(() => this.draw(), formulaPreviewDelay)
  }

  private draw() {
    const latex = this.input.value
    const drawing = ++this.drawing
    if (latex.trim() === '') {
      this.show({ empty: true })
      this.previewReady = Promise.resolve()
      return
    }
    if (isOverLimit(this.input)) {
      this.show({ error: formulaMessages.limit })
      this.previewReady = Promise.resolve()
      return
    }
    this.previewReady = this.config
      .render(latex)
      .then((result) => {
        if (drawing !== this.drawing) return
        this.show(
          'html' in result
            ? { html: result.html }
            : { error: t('editor.formulaError', { message: result.error }) },
        )
      })
      .catch(() => {
        if (drawing === this.drawing) this.show({ error: formulaMessages.previewFailed })
      })
  }

  private show(state: { empty: true } | { html: string } | { error: string }) {
    if ('html' in state) {
      // KaTeX's MathML with trust off (ADR-0151): no link, picture, class or style comes from the source.
      this.preview.innerHTML = state.html
      this.preview.dataset.state = 'drawn'
      this.error.hidden = true
      this.error.textContent = ''
      this.input.removeAttribute('aria-invalid')
      return
    }
    if ('error' in state) {
      // The last good drawing stays visible but faded, so a half-typed formula does not make the preview jump.
      this.preview.dataset.state = 'stale'
      this.error.textContent = state.error
      this.error.hidden = false
      this.input.setAttribute('aria-invalid', 'true')
      return
    }
    this.preview.textContent = formulaMessages.empty
    this.preview.dataset.state = 'empty'
    this.error.hidden = true
    this.error.textContent = ''
    this.input.removeAttribute('aria-invalid')
  }

  private fitRows() {
    this.input.rows = Math.max(minRows, this.input.value.split('\n').length)
  }

  private onKeydown(event: KeyboardEvent) {
    if (event.isComposing) return
    // Inside the source these keys edit the text; Editor.js must not take them for moving or removing blocks.
    if (
      event.key === 'Enter' ||
      ((event.key === 'Backspace' || event.key === 'Delete') && this.input.value !== '')
    ) {
      event.stopPropagation()
    }
  }
}
