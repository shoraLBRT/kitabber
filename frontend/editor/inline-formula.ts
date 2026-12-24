// Formulas in the line of a text in the editor (E05-26b, ADR-0151). «Формула в строке» on the floating panel turns the
// selected text into `<span data-formula="">LaTeX</span>` and opens its field (EditorFormulaPanel.vue); a press on a
// formula opens the field again. The source is always the element's own text, so saving, undo, copying and merging
// blocks carry it like any text. The drawing — the site's server's, with the function that draws the post page — is in
// the element's shadow root: the reader's view on screen and never part of the document. The editor also writes the
// source into the attribute, because a browser copies what it shows; cleanInline (inline.ts) empties it on save.
import type { API, InlineTool, InlineToolConstructorOptions, SanitizerConfig } from '@editorjs/editorjs'
import {
  inlineFormulaMaxLength,
  inlineFormulasMaxCount,
  inlineFormulasMaxTotal,
  normalizeFormula,
  type FormulaRender,
} from '../utils/formula'
import { t } from '../i18n'

const icon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 13h3l3 6 4-14h8"/><path d="m15 11 5 6"/><path d="m20 11-5 6"/></svg>'

const selector = 'span[data-formula]'

/** Draws sources at once: a drawing or KaTeX's message for each, in order; rejects when the server is out of reach. */
export type DrawFormulas = (sources: string[]) => Promise<FormulaRender[]>

/** The editor's way to the drawings: the site's BFF route with the person's session. */
export const bffDrawFormulas: DrawFormulas = (sources) =>
  $fetch<FormulaRender[]>('/bff/formula', { method: 'POST', body: { inline: sources } })

/** The event a formula sends up to open its field. */
export const formulaEditEvent = 'formula-edit'

/** The formula an event came from, or null. */
export function formulaAt(target: EventTarget | null): HTMLElement | null {
  return target instanceof Element ? target.closest<HTMLElement>(selector) : null
}

export function openFormula(element: HTMLElement) {
  element.dispatchEvent(new CustomEvent(formulaEditEvent, { bubbles: true }))
}

/** The source of a formula of the editor. */
export function formulaSource(element: HTMLElement): string {
  return normalizeFormula(element.textContent ?? '')
}

/** True when the document still takes `element` with `source` (the server's limits, InlineFormulas.cs). */
export function fitsFormulas(holder: HTMLElement, element: HTMLElement, source: string): boolean {
  const others = Array.from(holder.querySelectorAll<HTMLElement>(selector)).filter(
    (other) => other !== element,
  )
  const length = others.reduce((sum, other) => sum + formulaSource(other).length, source.length)
  return others.length < inlineFormulasMaxCount && length <= inlineFormulasMaxTotal
}

/** «Формула в строке»: the selected text becomes a formula; with a selected formula, its field opens. */
export class InlineFormulaTool implements InlineTool {
  static isInline = true
  static title = 'Inline formula'
  static get sanitize(): SanitizerConfig {
    return { span: { 'data-formula': true } } as unknown as SanitizerConfig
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
    button.dataset.tool = 'inlineFormula'
    this.button = button
    return button
  }

  surround(range: Range | null) {
    if (!range) return
    const content = range.cloneContents()
    const inside = formulaAt(range.commonAncestorContainer) ?? formulaAt(range.startContainer.parentElement)
    const selected = Array.from(content.querySelectorAll(selector))
    const existing =
      inside ??
      (selected.length === 1 && content.textContent?.trim() === selected[0]!.textContent?.trim()
        ? Array.from(this.editable(range)?.querySelectorAll<HTMLElement>(selector) ?? []).find((element) =>
            range.intersectsNode(element),
          )
        : undefined)
    this.api.inlineToolbar.close()
    if (existing) {
      openFormula(existing)
      return
    }
    const at = range.cloneRange()
    const source = normalizeFormula(range.toString())
    const element = document.createElement('span')
    element.setAttribute('data-formula', '')
    // Plain text becomes the source; a selection with a link, a mention, a footnote or a formula in it, or one too long
    // for a formula, stays, and an empty formula comes after it.
    if (source.length <= inlineFormulaMaxLength && !content.querySelector('a, sup, br, [data-formula]')) {
      element.textContent = source
      at.deleteContents()
    } else {
      at.collapse(false)
    }
    at.insertNode(element)
    // A no-break space after a formula at the end of the text, as after a mention: the caret needs a place there.
    const next = element.nextSibling
    if (!next || (next instanceof Text && next.data === '' && !next.nextSibling)) element.after('\u00a0')
    openFormula(element)
  }

  checkState(): boolean {
    this.button?.classList.remove('ce-inline-tool--active')
    return false
  }

  private editable(range: Range): Element | null {
    const node = range.commonAncestorContainer
    return (node instanceof Element ? node : node.parentElement)?.closest('[contenteditable="true"]') ?? null
  }
}

/**
 * Keeps every formula in the editor's texts drawn: whenever one appears (a draft opened, undo, a paste) or its source
 * changes, it becomes one uneditable unit and its drawing is asked for, all of them together, each source once. Until it
 * comes, or when it does not, the formula shows its source; a source in error shows itself with KaTeX's message.
 */
export function watchFormulas(holder: HTMLElement, draw: DrawFormulas = bffDrawFormulas): () => void {
  const known = new Map<string, FormulaRender>()
  const asked = new Set<string>()

  const show = (element: HTMLElement, source: string) => {
    const result = known.get(source)
    const root = element.shadowRoot ?? element.attachShadow({ mode: 'open' })
    const state = !result ? 'waiting' : 'html' in result ? 'drawn' : 'error'
    // KaTeX's MathML with trust off (ADR-0151); anything else is a slot: the element's own text, the source.
    if (result && 'html' in result) root.innerHTML = result.html
    else root.replaceChildren(document.createElement('slot'))
    set(element, 'data-state', state)
    set(
      element,
      'title',
      result && 'error' in result ? t('editor.formulaError', { message: result.error }) : source,
    )
  }

  const update = () => {
    const missing = new Set<string>()
    for (const element of holder.querySelectorAll<HTMLElement>(selector)) {
      const source = formulaSource(element)
      if (
        element.shadowRoot &&
        element.getAttribute('data-formula') === source &&
        element.dataset.state !== 'waiting'
      )
        continue
      set(element, 'contenteditable', 'false')
      set(element, 'data-formula', source)
      set(element, 'role', 'button')
      set(element, 'tabindex', '0')
      set(element, 'aria-label', t('editor.inlineFormulaLabel', { latex: source }))
      show(element, source)
      if (source && !known.has(source) && !asked.has(source)) missing.add(source)
    }
    if (missing.size > 0) void ask([...missing])
  }

  const ask = async (sources: string[]) => {
    sources.forEach((source) => asked.add(source))
    try {
      const results = await draw(sources)
      sources.forEach((source, index) => {
        if (results[index]) known.set(source, results[index])
      })
    } catch {
      // Out of reach: the sources stay on screen; the next change asks again.
    }
    sources.forEach((source) => asked.delete(source))
    for (const element of holder.querySelectorAll<HTMLElement>(selector)) {
      const source = formulaSource(element)
      if (known.has(source)) show(element, source)
    }
  }

  const onPress = (event: Event) => {
    const element = formulaAt(event.target)
    if (element && holder.contains(element)) openFormula(element)
  }
  const onKeydown = (event: KeyboardEvent) => {
    const element = formulaAt(event.target)
    if (!element || (event.key !== 'Enter' && event.key !== ' ')) return
    // Before Editor.js, which would split the block.
    event.preventDefault()
    event.stopPropagation()
    openFormula(element)
  }

  const observer = new MutationObserver(update)
  observer.observe(holder, { subtree: true, childList: true, characterData: true })
  holder.addEventListener('click', onPress)
  holder.addEventListener('keydown', onKeydown, true)
  update()
  return () => {
    observer.disconnect()
    holder.removeEventListener('click', onPress)
    holder.removeEventListener('keydown', onKeydown, true)
  }
}

/** Sets an attribute only when it changes: Editor.js takes every change of an attribute for a change of the block. */
function set(element: HTMLElement, name: string, value: string) {
  if (element.getAttribute(name) !== value) element.setAttribute(name, value)
}
