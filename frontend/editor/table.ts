// The «Таблица» block of the editor (E05-28, ADR-0153): rows of cells, each a text field with the inline tools (bold,
// italic, marker, link), stored as `{ withHeadings, content }` where content is rows of inline HTML of the same length.
// Under the table are the buttons that add a row or a column and remove the row or the column of the cell with the
// caret, and the «Первая строка — заголовок» switch. Enter goes to the cell below (in the last row it adds a row),
// Shift+Enter breaks the line, Tab is the browser's: the next cell or button. A paste into a cell is plain text.
//
// A table pasted from the clipboard (Excel, Google Sheets, LibreOffice, a web page, Word) becomes this block
// (acceptTables): the HTML `<table>` when the paste has nothing else, or text in tab-separated columns. Its cells are
// cleaned to the inline allow list (cleanInline), merged cells are split back into the grid with the text in the first
// one, and the size is cut to the limits of the server.
import type {
  API,
  BlockAPI,
  BlockTool,
  BlockToolConstructorOptions,
  SanitizerConfig,
  ToolboxConfig,
} from '@editorjs/editorjs'
import { cleanInline, cleanPastedHtml } from './inline'
import { textTags } from './text'
import { withoutMarkers } from '../utils/footnotes'
import {
  cellTextLength,
  normalizeTable,
  tableMaxColumns,
  tableMaxRows,
  tableMaxTextLength,
} from '../utils/table'
import { t } from '../i18n'

export interface TableData {
  withHeadings: boolean
  content: string[][]
}

/** The type of the block in the document and the name of its tool. */
export const tableType = 'table'

export const tableMessages = {
  cell: (row: number, column: number) => t('editor.tableCell', { row, column }),
  actions: t('editor.tableActions'),
  addRow: t('editor.tableAddRow'),
  addColumn: t('editor.tableAddColumn'),
  removeRow: (row: number) => t('editor.tableRemoveRow', { row }),
  removeColumn: (column: number) => t('editor.tableRemoveColumn', { column }),
  headings: t('editor.tableHeadings'),
  hint: t('editor.tableHint', { columns: tableMaxColumns, rows: tableMaxRows }),
} as const

/** Lucide (ISC, ADR-0011): table. */
export const tableIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 3v18"/><rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 9h18"/><path d="M3 15h18"/></svg>'

/** A new table: two rows of two empty cells. */
function emptyTable(): string[][] {
  return [
    ['', ''],
    ['', ''],
  ]
}

/** A cell with only `<br>` or spaces is empty. */
function cellHtml(cell: HTMLElement): string {
  return isBlank(cell.innerHTML) ? '' : cell.innerHTML
}

/** A cell of pasted HTML as clean inline markup on one line: the source's line breaks and indents are not text. */
function pastedCell(cell: HTMLTableCellElement): string {
  // The formatting a spreadsheet gives the cell by its style (bold, italic) is its text's: cleanPastedHtml reads it as
  // it does for Word, and the cell's paragraphs and list items become lines.
  const wrapper = cell.ownerDocument.createElement('span')
  const style = cell.getAttribute('style')
  if (style) wrapper.setAttribute('style', style)
  wrapper.innerHTML = cell.innerHTML
  const blocks = new DOMParser().parseFromString(cleanPastedHtml(wrapper.outerHTML), 'text/html').body
    .children
  const lines = Array.from(blocks).flatMap((block) =>
    block.localName === 'p' ? [block.innerHTML] : Array.from(block.children, (item) => item.innerHTML),
  )
  const html = withoutMarkers(cleanInline(lines.join('<br>')))
    .replace(/[ \t\n\r\f]+/g, ' ')
    .trim()
  return isBlank(html) ? '' : html
}

/** Only `<br>` or spaces: browsers leave a `<br>` in a field whose text was deleted. */
function isBlank(html: string): boolean {
  return (
    html
      .replace(/<br\s*\/?>/gi, '')
      .replace(/&nbsp;/g, ' ')
      .trim() === ''
  )
}

function escapeText(text: string): string {
  return text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

/**
 * Rows cut to the limits of the server (ADR-0153): at most tableMaxColumns cells and tableMaxRows rows, and no more
 * rows than fit tableMaxTextLength characters; null when no cell has text.
 */
function fitted(rows: string[][]): string[][] | null {
  const content: string[][] = []
  let length = 0
  for (const row of normalizeTable(rows)) {
    length += row.reduce((sum, cell) => sum + cellTextLength(cell), 0)
    if (length > tableMaxTextLength) break
    content.push(row)
  }
  return content.some((row) => row.some((cell) => cell !== '')) ? content : null
}

/**
 * The table of pasted HTML, or null when it has none or has text outside it (then the paste goes on as before). The
 * first `<table>` only; a merged cell (rowspan, colspan) keeps its text in its first cell and leaves the cells it
 * covered empty. The first row is the heading row when the table has a `thead` or its first row is all `th`.
 */
export function tableFromHtml(html: string): TableData | null {
  if (!/<table[\s>]/i.test(html)) return null
  const body = new DOMParser().parseFromString(html, 'text/html').body
  const table = body.querySelector('table')
  if (!table) return null
  const outside = body.cloneNode(true) as HTMLElement
  outside.querySelector('table')?.remove()
  outside.querySelectorAll('style, script, template').forEach((element) => element.remove())
  if ((outside.textContent ?? '').replace(/\u00a0/g, ' ').trim() !== '') return null

  const grid: (string | undefined)[][] = []
  const rows = Array.from(table.rows).slice(0, tableMaxRows)
  rows.forEach((row, r) => {
    const line = (grid[r] ??= [])
    let column = 0
    for (const cell of Array.from(row.cells)) {
      while (line[column] !== undefined) column++
      if (column >= tableMaxColumns) break
      const across = Math.min(Math.max(cell.colSpan || 1, 1), tableMaxColumns - column)
      const down = Math.min(Math.max(cell.rowSpan || 1, 1), rows.length - r)
      for (let i = 0; i < down; i++) {
        const covered = (grid[r + i] ??= [])
        for (let j = 0; j < across; j++) covered[column + j] = i === 0 && j === 0 ? pastedCell(cell) : ''
      }
      column += across
    }
  })
  const content = fitted(grid.map((line) => Array.from(line, (cell) => cell ?? '')))
  if (!content) return null
  const first = rows[0]
  const withHeadings =
    table.tHead !== null ||
    (first !== undefined &&
      first.cells.length > 0 &&
      Array.from(first.cells).every((cell) => cell.localName === 'th'))
  return { withHeadings, content }
}

/**
 * The table of pasted plain text in tab-separated columns (a spreadsheet's text, ADR-0153), or null: at least two
 * lines, each with the same number of tabs, and no line starting with one (that is indented text, not a table).
 */
export function tableFromText(text: string): TableData | null {
  const lines = text.replace(/\r\n?/g, '\n').replace(/\n+$/, '').split('\n')
  if (lines.length < 2) return null
  const tabs = (line: string) => line.split('\t').length - 1
  const count = tabs(lines[0]!)
  if (count === 0 || lines.some((line) => tabs(line) !== count || line.startsWith('\t'))) return null
  const content = fitted(lines.map((line) => line.split('\t').map((cell) => escapeText(cell.trim()))))
  return content ? { withHeadings: false, content } : null
}

/** The table a paste carries, by its HTML or else by its text; null when it carries none. */
export function tableOf(data: DataTransfer | null): TableData | null {
  if (!data) return null
  const html = data.getData('text/html')
  if (html.trim() !== '') return tableFromHtml(html)
  return tableFromText(data.getData('text/plain'))
}

/**
 * Turns pasted tables into table blocks in the editor at holder (`insert` puts the block after the caret's block);
 * returns the function that turns it off. The paste is taken before anything else sees it (capture on the holder, the
 * first listener): a paste into a native field (a code or a poll field) stays that field's.
 */
export function acceptTables(holder: HTMLElement, insert: (data: TableData) => void): () => void {
  const onPaste = (event: ClipboardEvent) => {
    const target = event.target
    if (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement) return
    const table = tableOf(event.clipboardData)
    if (!table) return
    event.preventDefault()
    event.stopImmediatePropagation()
    insert(table)
  }
  holder.addEventListener('paste', onPaste, true)
  return () => holder.removeEventListener('paste', onPaste, true)
}

export class TableTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Table', icon: tableIcon }
  }

  /** The cells take the tags of the text block (text.ts), so markup typed in them is kept. */
  static get sanitize(): SanitizerConfig {
    return Object.fromEntries(
      Object.entries(textTags()).map(([tag, attributes]) => [tag, () => attributes]),
    ) as unknown as SanitizerConfig
  }

  // Editor.js does not paste into a cell: the cell takes plain text itself, and acceptTables takes a pasted table.
  static get pasteConfig() {
    return false as const
  }

  // Enter is the table's own (the cell below), so Editor.js does not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly table: HTMLTableElement
  private readonly body: HTMLTableSectionElement
  private readonly buttons: Record<
    'addRow' | 'addColumn' | 'removeRow' | 'removeColumn',
    HTMLButtonElement | null
  >
  private readonly headings: HTMLInputElement | null = null
  private active = { row: 0, column: 0 }

  constructor({ data, api, block, readOnly }: BlockToolConstructorOptions<Partial<TableData>>) {
    this.api = api
    this.block = block
    this.readOnly = readOnly
    const content = normalizeTable(data?.content)
    const rows = content.length > 0 ? content : emptyTable()

    this.element = document.createElement('div')
    this.element.classList.add('ce-table')
    this.element.dataset.testid = 'table-block'
    const scroll = document.createElement('div')
    scroll.classList.add('ce-table__scroll')
    this.table = document.createElement('table')
    this.table.classList.add('ce-table__table')
    this.body = document.createElement('tbody')
    this.table.append(this.body)
    rows.forEach((cells) => this.body.append(this.createRow(cells)))
    scroll.append(this.table)
    this.element.append(scroll)
    this.buttons = { addRow: null, addColumn: null, removeRow: null, removeColumn: null }

    if (!readOnly) {
      const actions = document.createElement('div')
      actions.classList.add('ce-table__actions')
      actions.setAttribute('role', 'group')
      actions.setAttribute('aria-label', tableMessages.actions)
      const button = (name: keyof typeof this.buttons, text: string, action: () => void) => {
        const element = document.createElement('button')
        element.type = 'button'
        element.classList.add('ce-table__button')
        element.dataset.testid = `table-${name.replace(/[A-Z]/g, (c) => `-${c.toLowerCase()}`)}`
        element.textContent = text
        element.addEventListener('click', action)
        this.buttons[name] = element
        actions.append(element)
      }
      button('addRow', tableMessages.addRow, () => this.addRow())
      button('addColumn', tableMessages.addColumn, () => this.addColumn())
      button('removeRow', '', () => this.removeRow())
      button('removeColumn', '', () => this.removeColumn())

      const setting = document.createElement('label')
      setting.classList.add('ce-table__setting')
      const headings = document.createElement('input')
      headings.type = 'checkbox'
      headings.dataset.testid = 'table-headings'
      headings.addEventListener('change', () => {
        this.showHeadings()
        this.block?.dispatchChange()
      })
      setting.append(headings, document.createTextNode(tableMessages.headings))
      actions.append(setting)
      this.headings = headings

      const hint = document.createElement('p')
      hint.classList.add('ce-table__hint')
      hint.textContent = tableMessages.hint
      this.element.append(actions, hint)

      this.table.addEventListener('focusin', (event) => this.onFocus(event))
      this.table.addEventListener('keydown', (event) => this.onKeydown(event))
      this.table.addEventListener('paste', (event) => this.onCellPaste(event))
    }
    if (this.headings) this.headings.checked = data?.withHeadings === true
    this.table.classList.toggle('ce-table__table--headings', data?.withHeadings === true)
    this.update()
  }

  render(): HTMLElement {
    return this.element
  }

  save(): TableData {
    return {
      withHeadings: this.table.classList.contains('ce-table__table--headings'),
      content: this.rows().map((row) => this.cellsOf(row).map((cell) => cellHtml(cell))),
    }
  }

  // An empty table is kept like an empty paragraph, so block indexes of the saved document match the editor's; the
  // document leaves it out (document.ts).
  validate(): boolean {
    return true
  }

  private rows(): HTMLTableRowElement[] {
    return Array.from(this.body.children) as HTMLTableRowElement[]
  }

  private cellsOf(row: Element): HTMLTableCellElement[] {
    return Array.from(row.children) as HTMLTableCellElement[]
  }

  private createRow(cells: readonly string[]): HTMLTableRowElement {
    const row = document.createElement('tr')
    row.append(...cells.map((html) => this.createCell(html)))
    return row
  }

  private get columns(): number {
    return this.body.firstElementChild?.children.length ?? 0
  }

  private createCell(html: string): HTMLTableCellElement {
    const cell = document.createElement('td')
    cell.classList.add('ce-table__cell')
    cell.contentEditable = this.readOnly ? 'false' : 'true'
    cell.dir = 'auto'
    cell.innerHTML = html
    return cell
  }

  private cellAt(row: number, column: number): HTMLTableCellElement | null {
    return (this.body.children[row]?.children[column] as HTMLTableCellElement | undefined) ?? null
  }

  private showHeadings() {
    this.table.classList.toggle('ce-table__table--headings', this.headings?.checked === true)
  }

  /** The labels of the cells and of the remove buttons, and which buttons may be pressed now. */
  private update() {
    const rows = this.rows()
    const columns = this.columns
    this.active = {
      row: Math.min(this.active.row, rows.length - 1),
      column: Math.min(this.active.column, columns - 1),
    }
    rows.forEach((row, r) =>
      this.cellsOf(row).forEach((cell, c) => {
        cell.setAttribute('aria-label', tableMessages.cell(r + 1, c + 1))
      }),
    )
    const { addRow, addColumn, removeRow, removeColumn } = this.buttons
    if (addRow) addRow.disabled = rows.length >= tableMaxRows
    if (addColumn) addColumn.disabled = columns >= tableMaxColumns
    if (removeRow) {
      removeRow.textContent = tableMessages.removeRow(this.active.row + 1)
      removeRow.disabled = rows.length <= 1
    }
    if (removeColumn) {
      removeColumn.textContent = tableMessages.removeColumn(this.active.column + 1)
      removeColumn.disabled = columns <= 1
    }
  }

  private changed(focus: { row: number; column: number }) {
    this.active = focus
    this.update()
    this.block?.dispatchChange()
    this.focus(this.active.row, this.active.column)
  }

  private focus(row: number, column: number) {
    const cell = this.cellAt(row, column)
    if (!cell) return
    cell.focus()
    const selection = window.getSelection()
    if (!selection) return
    const range = document.createRange()
    range.selectNodeContents(cell)
    range.collapse(false)
    selection.removeAllRanges()
    selection.addRange(range)
  }

  /** A row under the caret's row, with as many cells as the table has columns. */
  addRow(after = this.active.row) {
    if (this.rows().length >= tableMaxRows) return
    const columns = Math.max(this.columns, 1)
    const row = this.createRow(Array<string>(columns).fill(''))
    this.body.insertBefore(row, this.body.children[after + 1] ?? null)
    this.changed({ row: after + 1, column: Math.min(this.active.column, columns - 1) })
  }

  /** A column to the right of the caret's column. */
  addColumn() {
    if (this.columns >= tableMaxColumns) return
    const at = this.active.column + 1
    for (const row of this.rows()) row.insertBefore(this.createCell(''), row.children[at] ?? null)
    this.changed({ row: this.active.row, column: at })
  }

  /** The caret's row, when there is another. */
  removeRow() {
    if (this.rows().length <= 1) return
    this.body.children[this.active.row]?.remove()
    this.changed({ row: Math.max(0, this.active.row - 1), column: this.active.column })
  }

  /** The caret's column, when there is another. */
  removeColumn() {
    if (this.columns <= 1) return
    for (const row of this.rows()) row.children[this.active.column]?.remove()
    this.changed({ row: this.active.row, column: Math.max(0, this.active.column - 1) })
  }

  private onFocus(event: FocusEvent) {
    const cell = event.target instanceof HTMLElement ? event.target.closest('td') : null
    const row = cell?.parentElement
    if (!cell || !(row instanceof HTMLTableRowElement)) return
    this.active = { row: this.rows().indexOf(row), column: this.cellsOf(row).indexOf(cell) }
    this.update()
  }

  /**
   * Enter goes to the cell below, adding a row under the last one; Shift+Enter is the browser's line break. Tab,
   * Backspace and Delete stay the browser's inside the cell: Editor.js would leave the table or remove the block.
   */
  private onKeydown(event: KeyboardEvent) {
    if (event.isComposing) return
    if (event.key === 'Tab' || event.key === 'Backspace' || event.key === 'Delete') {
      event.stopPropagation()
      return
    }
    if (event.key !== 'Enter' || event.shiftKey) return
    event.preventDefault()
    event.stopPropagation()
    const { row, column } = this.active
    if (row + 1 < this.rows().length) this.focus(row + 1, column)
    else if (this.rows().length < tableMaxRows) this.addRow(row)
    else {
      // The last row of the largest table: Enter goes on with a text block after the table.
      const index = this.block
        ? this.api.blocks.getBlockIndex(this.block.id)
        : this.api.blocks.getCurrentBlockIndex()
      if (index < 0) return
      this.api.blocks.insert('paragraph', { text: '' }, undefined, index + 1, true)
      this.api.caret.setToBlock(index + 1, 'start')
    }
  }

  /** A paste into a cell is its plain text (a pasted table is acceptTables'). */
  private onCellPaste(event: ClipboardEvent) {
    if (event.defaultPrevented) return
    const text = event.clipboardData?.getData('text/plain') ?? ''
    event.preventDefault()
    if (text !== '') document.execCommand('insertText', false, text.replace(/\r\n?|\n/g, ' '))
  }
}
