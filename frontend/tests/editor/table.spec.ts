import type { BlockToolConstructorOptions } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { blockText, toEditorData, toPostDocument } from '../../editor/document'
import {
  acceptTables,
  tableFromHtml,
  tableFromText,
  tableMessages,
  TableTool,
  type TableData,
} from '../../editor/table'
import { viewBlocks } from '../../utils/post-blocks'
import { normalizeTable, tableMaxColumns, tableMaxRows } from '../../utils/table'

// E05-28, ADR-0153: «Таблица» — rows and columns added and removed under the table, a pasted table recognised from
// its HTML or tab-separated text, and on the post page a real <table> that scrolls inside its block.

const marker = '<sup data-footnote="0198c0de-1111-7222-8333-944455556661"></sup>'

function setup(data: Partial<TableData>, readOnly = false) {
  const api = {
    blocks: { insert: vi.fn(), getBlockIndex: vi.fn(() => 2), getCurrentBlockIndex: vi.fn(() => 2) },
    caret: { setToBlock: vi.fn() },
  }
  const block = { id: 't1', dispatchChange: vi.fn() }
  const tool = new TableTool({ data, api, block, readOnly } as unknown as BlockToolConstructorOptions<
    Partial<TableData>
  >)
  const holder = document.createElement('div')
  holder.append(tool.render())
  document.body.append(holder)
  const cells = () =>
    Array.from(holder.querySelectorAll('tr')).map((row) =>
      Array.from(row.querySelectorAll<HTMLElement>('td')),
    )
  const cell = (row: number, column: number) => cells()[row]![column]!
  const button = (name: string) => holder.querySelector<HTMLButtonElement>(`[data-testid="table-${name}"]`)!
  const press = (target: HTMLElement, key: string, options: KeyboardEventInit = {}) => {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...options })
    target.dispatchEvent(event)
    return event
  }
  const focus = (row: number, column: number) => {
    cell(row, column).dispatchEvent(new FocusEvent('focusin', { bubbles: true }))
  }
  const texts = () => cells().map((row) => row.map((c) => c.innerHTML))
  return { api, block, tool, holder, cells, cell, button, press, focus, texts, save: () => tool.save() }
}

afterEach(() => {
  document.body.innerHTML = ''
})

describe('table tool', () => {
  it('is «Table» in the block menu with an icon and takes no paste of Editor.js', () => {
    expect((TableTool.toolbox as { title: string }).title).toBe('Table')
    expect((TableTool.toolbox as { icon: string }).icon).toContain('<svg')
    expect(TableTool.pasteConfig).toBe(false)
  })

  it('starts as two rows of two empty, labelled cells', () => {
    const { cells, cell, save } = setup({})
    expect(cells().map((row) => row.length)).toEqual([2, 2])
    expect(cell(1, 0).contentEditable).toBe('true')
    expect(cell(1, 0).getAttribute('aria-label')).toBe('Строка 2, столбец 1')
    expect(save()).toEqual({
      withHeadings: false,
      content: [
        ['', ''],
        ['', ''],
      ],
    })
  })

  it('renders the stored cells with their markup and pads a short row', () => {
    const { texts, save } = setup({ withHeadings: true, content: [['<b>Город</b>', 'Жители'], ['Казань']] })
    expect(texts()).toEqual([
      ['<b>Город</b>', 'Жители'],
      ['Казань', ''],
    ])
    expect(save()).toEqual({
      withHeadings: true,
      content: [
        ['<b>Город</b>', 'Жители'],
        ['Казань', ''],
      ],
    })
  })

  it('adds a row under the caret row and a column right of the caret column', () => {
    const { button, focus, texts, block, cell } = setup({
      content: [
        ['a', 'b'],
        ['c', 'd'],
      ],
    })
    focus(0, 0)
    button('add-row').click()
    expect(texts()).toEqual([
      ['a', 'b'],
      ['', ''],
      ['c', 'd'],
    ])
    expect(document.activeElement).toBe(cell(1, 0))

    focus(0, 0)
    button('add-column').click()
    expect(texts()).toEqual([
      ['a', '', 'b'],
      ['', '', ''],
      ['c', '', 'd'],
    ])
    expect(document.activeElement).toBe(cell(0, 1))
    expect(block.dispatchChange).toHaveBeenCalledTimes(2)
  })

  it('removes the row and the column of the caret cell and names them on the buttons', () => {
    const { button, focus, texts } = setup({
      content: [
        ['a', 'b', 'c'],
        ['d', 'e', 'f'],
      ],
    })
    focus(1, 1)
    expect(button('remove-row').textContent).toBe('Удалить строку 2')
    expect(button('remove-column').textContent).toBe('Удалить столбец 2')

    button('remove-column').click()
    expect(texts()).toEqual([
      ['a', 'c'],
      ['d', 'f'],
    ])
    button('remove-row').click()
    expect(texts()).toEqual([['a', 'c']])
    expect(button('remove-row').disabled).toBe(true)

    button('remove-column').click()
    expect(texts()).toEqual([['c']])
    expect(button('remove-column').disabled).toBe(true)
    button('remove-column').click()
    button('remove-row').click()
    expect(texts()).toEqual([['c']])
  })

  it('stops adding at the limits of the server', () => {
    const wide = setup({ content: [Array<string>(tableMaxColumns).fill('x')] })
    expect(wide.button('add-column').disabled).toBe(true)
    wide.button('add-column').click()
    expect(wide.cells()[0]).toHaveLength(tableMaxColumns)

    const long = setup({ content: Array.from({ length: tableMaxRows }, () => ['x']) })
    expect(long.button('add-row').disabled).toBe(true)
  })

  it('switches the heading row and saves the switch', () => {
    const { holder, save, block } = setup({ content: [['a']] })
    const box = holder.querySelector<HTMLInputElement>('[data-testid="table-headings"]')!
    expect(box.checked).toBe(false)
    expect(box.closest('label')?.textContent).toBe(tableMessages.headings)
    box.click()
    expect(save().withHeadings).toBe(true)
    expect(holder.querySelector('table')?.classList.contains('ce-table__table--headings')).toBe(true)
    expect(block.dispatchChange).toHaveBeenCalled()
  })

  it('goes to the cell below on Enter, adds a row under the last one, and leaves Shift+Enter to the browser', () => {
    const { cell, press, focus, texts } = setup({
      content: [
        ['a', 'b'],
        ['c', 'd'],
      ],
    })
    focus(0, 1)
    expect(press(cell(0, 1), 'Enter', { shiftKey: true }).defaultPrevented).toBe(false)
    expect(press(cell(0, 1), 'Enter').defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(cell(1, 1))

    focus(1, 1)
    press(cell(1, 1), 'Enter')
    expect(texts()).toEqual([
      ['a', 'b'],
      ['c', 'd'],
      ['', ''],
    ])
    expect(document.activeElement).toBe(cell(2, 1))
  })

  it('keeps Tab, Backspace and Delete inside the cell, away from Editor.js', () => {
    const { cell, holder } = setup({ content: [['a']] })
    const outside = vi.fn()
    holder.addEventListener('keydown', outside)
    for (const key of ['Tab', 'Backspace', 'Delete']) {
      const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })
      cell(0, 0).dispatchEvent(event)
      expect(event.defaultPrevented).toBe(false)
    }
    expect(outside).not.toHaveBeenCalled()
  })

  it('pastes plain text into a cell, on one line', () => {
    const { cell } = setup({ content: [['a']] })
    const exec = vi.fn(() => true)
    Object.defineProperty(document, 'execCommand', { configurable: true, value: exec })
    const data = new DataTransfer()
    data.setData('text/html', '<b onclick="x()">жирный</b>')
    data.setData('text/plain', 'раз\nдва')
    const event = new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true })
    cell(0, 0).dispatchEvent(event)
    expect(event.defaultPrevented).toBe(true)
    expect(exec).toHaveBeenCalledWith('insertText', false, 'раз два')
  })

  it('shows the cells without editing and without the buttons when read-only', () => {
    const { cell, holder } = setup({ content: [['a']] }, true)
    expect(cell(0, 0).contentEditable).toBe('false')
    expect(holder.querySelector('.ce-table__actions')).toBeNull()
  })
})

// The HTML a spreadsheet puts on the clipboard, shortened: Excel's fragment with its styles and comments, Google
// Sheets' wrapper with a style element in the body.
const excelHtml = `<html xmlns:o="urn:schemas-microsoft-com:office:office"><head><style>.xl65{font-weight:700}</style></head>
<body link="#0563C1"><table border=0 cellpadding=0 cellspacing=0 width=128>
<!--StartFragment-->
 <col width=64 span=2>
 <tr height=20>
  <td height=20 class=xl65 width=64>Город</td>
  <td class=xl65 width=64>Жители,
  млн</td>
 </tr>
 <tr height=20>
  <td height=20>Казань</td>
  <td align=right>1,3</td>
 </tr>
<!--EndFragment-->
</table></body></html>`

const sheetsHtml = `<meta charset="utf-8"><google-sheets-html-origin><style type="text/css"><!--td {border: 1px solid #cccccc;}--></style><table xmlns="http://www.w3.org/1999/xhtml" cellspacing="0" cellpadding="0" dir="ltr" border="1" data-sheets-root="1"><colgroup><col width="100"/><col width="100"/></colgroup><tbody><tr style="height:21px;"><td style="font-weight:bold;" data-sheets-value="{&quot;1&quot;:2}">Город</td><td data-sheets-value="{&quot;1&quot;:2}">Жители</td></tr><tr><td>Казань</td><td>1,3</td></tr></tbody></table></google-sheets-html-origin>`

describe('pasted tables', () => {
  it('reads the table Excel puts on the clipboard', () => {
    expect(tableFromHtml(excelHtml)).toEqual({
      withHeadings: false,
      content: [
        ['Город', 'Жители, млн'],
        ['Казань', '1,3'],
      ],
    })
  })

  it('reads the table of Google Sheets, its style element is not text', () => {
    expect(tableFromHtml(sheetsHtml)?.content).toEqual([
      ['<b>Город</b>', 'Жители'],
      ['Казань', '1,3'],
    ])
  })

  it('takes a thead or a first row of th as the heading row', () => {
    expect(
      tableFromHtml('<table><thead><tr><td>A</td></tr></thead><tbody><tr><td>1</td></tr></tbody></table>'),
    ).toEqual({ withHeadings: true, content: [['A'], ['1']] })
    expect(
      tableFromHtml('<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>')
        ?.withHeadings,
    ).toBe(true)
    expect(tableFromHtml('<table><tr><th>A</th><td>B</td></tr></table>')?.withHeadings).toBe(false)
  })

  it('splits merged cells back into the grid with the text in the first one', () => {
    const html = `<table>
      <tr><td colspan="2">Шапка</td><td rowspan="2">Справа</td></tr>
      <tr><td>a</td><td>b</td></tr>
      <tr><td>c</td></tr>
    </table>`
    expect(tableFromHtml(html)?.content).toEqual([
      ['Шапка', '', 'Справа'],
      ['a', 'b', ''],
      ['c', '', ''],
    ])
  })

  it('cleans the cells to the inline allow list and drops footnote markers', () => {
    const html = `<table><tr><td><script>alert(1)</script><img src=x onerror="alert(1)"><b onclick="x()">да</b> <a href="javascript:alert(1)">нет</a>${marker}</td><td><a href="https://example.test/">ссылка</a></td></tr></table>`
    const [[first, second]] = tableFromHtml(html)!.content as [[string, string]]
    expect(first).toBe('<b>да</b> нет')
    expect(second).toMatch(/^<a href="https:\/\/example\.test\/" rel="[^"]+">ссылка<\/a>$/)
  })

  it('leaves a paste with text outside the table, or with no text in it, to Editor.js', () => {
    expect(tableFromHtml('<p>Вступление</p><table><tr><td>a</td></tr></table>')).toBeNull()
    expect(tableFromHtml('<table><tr><td> </td><td><br></td></tr></table>')).toBeNull()
    expect(tableFromHtml('<p>Нет таблицы</p>')).toBeNull()
  })

  it('cuts a large table to the limits of the server', () => {
    const row = `<tr>${'<td>x</td>'.repeat(tableMaxColumns + 5)}</tr>`
    const content = tableFromHtml(`<table>${row.repeat(tableMaxRows + 5)}</table>`)!.content
    expect(content).toHaveLength(tableMaxRows)
    expect(content[0]).toHaveLength(tableMaxColumns)

    const long = `<tr><td>${'я'.repeat(1000)}</td></tr>`
    expect(tableFromHtml(`<table>${long.repeat(30)}</table>`)!.content).toHaveLength(20)
  })

  it('reads text in tab-separated columns, escaped, and not indented text', () => {
    expect(tableFromText('Город\tЖители\r\nКазань\t<b>1,3</b>\r\n')).toEqual({
      withHeadings: false,
      content: [
        ['Город', 'Жители'],
        ['Казань', '&lt;b&gt;1,3&lt;/b&gt;'],
      ],
    })
    expect(tableFromText('один\tдва')).toBeNull()
    expect(tableFromText('a\tb\nc')).toBeNull()
    expect(tableFromText('\tкод();\n\tещё();')).toBeNull()
    expect(tableFromText('просто текст\nвторая строка')).toBeNull()
  })

  describe('acceptTables', () => {
    const paste = (target: HTMLElement, data: Record<string, string>) => {
      const transfer = new DataTransfer()
      for (const [type, value] of Object.entries(data)) transfer.setData(type, value)
      const event = new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true })
      target.dispatchEvent(event)
      return event
    }

    function holder() {
      const element = document.createElement('div')
      const field = document.createElement('div')
      field.contentEditable = 'true'
      const textarea = document.createElement('textarea')
      element.append(field, textarea)
      document.body.append(element)
      const insert = vi.fn()
      const later = vi.fn()
      const stop = acceptTables(element, insert)
      element.addEventListener('paste', later, true)
      return { element, field, textarea, insert, later, stop }
    }

    it('turns a pasted table into a block before anything else sees the paste', () => {
      const { field, insert, later, stop } = holder()
      const event = paste(field, { 'text/html': sheetsHtml, 'text/plain': 'Город\tЖители\nКазань\t1,3' })
      expect(event.defaultPrevented).toBe(true)
      expect(insert).toHaveBeenCalledWith(expect.objectContaining({ content: expect.any(Array) }))
      expect(later).not.toHaveBeenCalled()
      stop()
    })

    it('takes tab-separated text when the paste has no HTML', () => {
      const { field, insert, stop } = holder()
      paste(field, { 'text/plain': 'a\tb\nc\td' })
      expect(insert).toHaveBeenCalledWith({
        withHeadings: false,
        content: [
          ['a', 'b'],
          ['c', 'd'],
        ],
      })
      stop()
    })

    it('leaves text, HTML without a table and pastes into native fields as they were', () => {
      const { field, textarea, insert, later, stop } = holder()
      expect(paste(field, { 'text/plain': 'просто текст' }).defaultPrevented).toBe(false)
      expect(paste(field, { 'text/html': '<p>a\tb</p>', 'text/plain': 'a\tb\nc\td' }).defaultPrevented).toBe(
        false,
      )
      expect(paste(textarea, { 'text/plain': 'a\tb\nc\td' }).defaultPrevented).toBe(false)
      expect(insert).not.toHaveBeenCalled()
      expect(later).toHaveBeenCalledTimes(3)
      stop()
      paste(field, { 'text/plain': 'a\tb\nc\td' })
      expect(insert).not.toHaveBeenCalled()
    })
  })
})

describe('table document', () => {
  it('writes the table cleaned like a paragraph, padded, without markers, and reads it back', () => {
    const document = toPostDocument({
      blocks: [
        {
          id: 't1',
          type: 'table',
          data: { withHeadings: true, content: [['<b>да</b><script>x</script>', `Факт${marker}`], ['один']] },
        },
      ],
    })
    expect(document.blocks).toEqual([
      {
        id: 't1',
        type: 'table',
        data: {
          withHeadings: true,
          content: [
            ['<b>да</b>', 'Факт'],
            ['один', ''],
          ],
        },
      },
    ])
    expect(toEditorData(document).blocks[0]).toEqual({
      id: 't1',
      type: 'table',
      data: {
        withHeadings: true,
        content: [
          ['<b>да</b>', 'Факт'],
          ['один', ''],
        ],
      },
    })
    expect(blockText(document.blocks[0]!)).toBe('да Факт один ')
  })

  it('leaves a table without text out of the document', () => {
    const document = toPostDocument({
      blocks: [
        {
          id: 't1',
          type: 'table',
          data: {
            withHeadings: false,
            content: [
              ['', '<br>'],
              ['', ''],
            ],
          },
        },
      ],
    })
    expect(document.blocks).toEqual([])
  })

  it('normalizes rows to one width within the limits', () => {
    expect(normalizeTable([['a'], ['b', 'c'], 'x', [1]])).toEqual([
      ['a', ''],
      ['b', 'c'],
      ['', ''],
    ])
    expect(normalizeTable('rows')).toEqual([])
    expect(normalizeTable([[]])).toEqual([])
  })
})

const doc = (data: unknown) => ({ version: 1, blocks: [{ id: 't1', type: 'table', data }] })

describe('table on the post page', () => {
  it('reads the rows for drawing, and a broken table as unknown', () => {
    expect(viewBlocks(doc({ withHeadings: true, content: [['A', 'B'], ['1']] }))).toEqual([
      {
        kind: 'table',
        key: 't1',
        headings: true,
        rows: [
          ['A', 'B'],
          ['1', ''],
        ],
      },
    ])
    expect(viewBlocks(doc({ content: 'x' }))).toEqual([{ kind: 'unknown', key: 't1', type: 'table' }])
  })

  it('draws a table with its heading row in thead of th scope="col", in a focusable named region', () => {
    const wrapper = mount(PostBlocks, {
      props: {
        document: doc({
          withHeadings: true,
          content: [
            ['<b>Город</b>', 'Жители'],
            ['Казань', '1,3'],
          ],
        }),
      },
    })
    const region = wrapper.get('[data-testid="post-block-table"]')
    expect(region.attributes('role')).toBe('region')
    expect(region.attributes('tabindex')).toBe('0')
    expect(region.attributes('aria-label')).toBe('Таблица, прокручивается вбок')
    const heads = region.findAll('thead th')
    expect(heads.map((th) => th.attributes('scope'))).toEqual(['col', 'col'])
    expect(heads[0]!.html()).toContain('<b>Город</b>')
    expect(region.findAll('tbody tr')).toHaveLength(1)
    expect(region.findAll('tbody td').map((td) => td.text())).toEqual(['Казань', '1,3'])
  })

  it('draws a table without a heading row with no thead', () => {
    const wrapper = mount(PostBlocks, {
      props: { document: doc({ withHeadings: false, content: [['a', 'b']] }) },
    })
    expect(wrapper.find('thead').exists()).toBe(false)
    expect(wrapper.findAll('tbody td')).toHaveLength(2)
  })

  it('cleans what a stored cell holds and draws the table on the server', async () => {
    const rendered = await renderToString(
      createSSRApp({
        render: () =>
          h(PostBlocks, {
            document: doc({ withHeadings: false, content: [['<img src=x onerror="alert(1)">Текст']] }),
          }),
      }),
    )
    expect(rendered).toContain('<table')
    expect(rendered).toContain('Текст')
    expect(rendered).not.toContain('onerror')
  })
})
