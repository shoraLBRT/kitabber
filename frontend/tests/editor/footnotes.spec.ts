import type { BlockToolConstructorOptions, InlineToolConstructorOptions } from '@editorjs/editorjs'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { toPostDocument } from '../../editor/document'
import {
  addFootnote,
  FootnotesTool,
  FootnoteTool,
  newFootnoteId,
  reconcileFootnotes,
  sourceUrl,
  type FootnotesData,
} from '../../editor/footnotes'
import { cleanInline, cleanPastedHtml } from '../../editor/inline'
import { withMentionLabels } from '../../editor/mentions'

// E05-27, ADR-0152: «Сноска» on the floating panel puts a marker after the selection and an entry in «Источники» at the
// end; the entries are numbered by the order of their markers; the document is put right as the server does.

const A = '0198c0de-1111-7222-8333-944455556661'
const B = '0198c0de-1111-7222-8333-944455556662'
const C = '0198c0de-1111-7222-8333-944455556663'
const marker = (id: string) => `<sup data-footnote="${id}"></sup>`

afterEach(() => {
  document.body.innerHTML = ''
})

/** An editor of a paragraph's field and a footnotes block, as Editor.js lays them out. */
function editor(text: string, items: FootnotesData['items'] = [], readOnly = false) {
  const root = document.createElement('div')
  root.classList.add('codex-editor')
  const field = document.createElement('div')
  field.contentEditable = 'true'
  field.innerHTML = text
  const tool = new FootnotesTool({ data: { items }, readOnly } as unknown as BlockToolConstructorOptions<
    Partial<FootnotesData>
  >)
  root.append(field, tool.render())
  document.body.append(root)
  tool.rendered()
  const entries = () => Array.from(root.querySelectorAll<HTMLElement>('.ce-footnotes__item'))
  const numbers = () => entries().map((item) => item.querySelector('.ce-footnotes__number')!.textContent)
  return { root, field, tool, entries, numbers }
}

describe('footnote marker in inline HTML', () => {
  it('keeps the id alone, outside formatting, and never joins two markers', () => {
    expect(
      cleanInline(`a<b>b<sup data-footnote="${A.toUpperCase()}" class="x">[1]</sup></b>${marker(B)}`),
    ).toBe(`a<b>b</b>${marker(A)}${marker(B)}`)
  })

  it('unwraps a sup that is not a marker and drops markers in pasted HTML', () => {
    expect(cleanInline('x<sup>2</sup><sup data-footnote="1"></sup>')).toBe('x2')
    expect(cleanPastedHtml(`<p>Цитата${marker(A)}</p>`)).toBe('<p>Цитата</p>')
  })
})

describe('FootnoteTool', () => {
  function setup(html: string) {
    const field = document.createElement('div')
    field.contentEditable = 'true'
    field.innerHTML = html
    document.body.append(field)
    const block = { name: 'footnotes', call: vi.fn() }
    const api = {
      inlineToolbar: { close: vi.fn() },
      blocks: {
        getBlocksCount: vi.fn(() => 1),
        getBlockByIndex: vi.fn(() => ({ name: 'paragraph' })),
        insert: vi.fn(() => block),
      },
    }
    const tool = new FootnoteTool({ api } as unknown as InlineToolConstructorOptions)
    return { field, api, tool, block }
  }

  it('is «Сноска» on the panel', () => {
    const { tool } = setup('')
    const button = tool.render()
    expect(button.dataset.tool).toBe('footnote')
    expect(FootnoteTool.title).toBe('Footnote')
    expect(tool.checkState()).toBe(false)
  })

  it('puts the marker after the selection and adds its entry in a new «Источники» block at the end', () => {
    const { field, api, tool, block } = setup('Земля круглая, это факт.')
    const range = document.createRange()
    range.setStart(field.firstChild!, 6)
    range.setEnd(field.firstChild!, 13)
    tool.surround(range)
    const sup = field.querySelector('sup[data-footnote]')!
    const id = sup.getAttribute('data-footnote')!
    expect(id).toMatch(/^[0-9a-f-]{36}$/)
    expect(field.innerHTML).toBe(`Земля круглая${marker(id)}, это факт.`)
    expect(api.blocks.insert).toHaveBeenCalledWith(
      'footnotes',
      { items: [{ id, text: '', url: '' }] },
      undefined,
      1,
      false,
    )
    expect(block.call).toHaveBeenCalledWith('focusEntry', id)
    expect(api.inlineToolbar.close).toHaveBeenCalled()
  })

  it('puts the marker after a link the selection ends in', () => {
    const { field, tool } = setup('<a href="https://example.test/">ссылка</a> дальше')
    const text = field.querySelector('a')!.firstChild!
    const range = document.createRange()
    range.setStart(text, 0)
    range.setEnd(text, 3)
    tool.surround(range)
    expect(field.querySelector('a sup')).toBeNull()
    expect(field.querySelector('a + sup[data-footnote]')).not.toBeNull()
  })

  it('adds the entry to the «Источники» block there is', () => {
    const existing = { name: 'footnotes', call: vi.fn() }
    const api = {
      blocks: {
        getBlocksCount: () => 2,
        getBlockByIndex: (i: number) => (i === 1 ? existing : {}),
        insert: vi.fn(),
      },
    }
    addFootnote(api as never, A)
    expect(existing.call).toHaveBeenCalledWith('add', A)
    expect(api.blocks.insert).not.toHaveBeenCalled()
  })

  it('makes UUIDs the server reads', () => {
    expect(newFootnoteId()).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/)
  })
})

describe('FootnotesTool', () => {
  it('numbers the entries by the order of their markers and flags one no marker points to', () => {
    const { entries, numbers } = editor(`Раз${marker(B)}, два${marker(A)}.`, [
      { id: A, text: 'Первая', url: '' },
      { id: C, text: 'Ничья', url: '' },
      { id: B, text: 'Вторая', url: 'https://example.test/b' },
    ])
    expect(entries().map((item) => item.dataset.id)).toEqual([B, A, C])
    expect(numbers()).toEqual(['1', '2', '—'])
    expect(entries()[2]!.classList.contains('ce-footnotes__item--unused')).toBe(true)
    expect(entries()[0]!.querySelector('.ce-footnotes__text')!.getAttribute('aria-label')).toBe(
      'Текст сноски 1',
    )
    expect(entries()[0]!.querySelector<HTMLInputElement>('.ce-footnotes__url')!.value).toBe(
      'https://example.test/b',
    )
  })

  it('renumbers when the text changes', async () => {
    const { field, numbers, entries } = editor(`x${marker(A)} y${marker(B)}`, [
      { id: A, text: 'a', url: '' },
      { id: B, text: 'b', url: '' },
    ])
    field.querySelector(`sup[data-footnote="${A}"]`)!.remove()
    field.insertAdjacentHTML('beforeend', marker(A))
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(entries().map((item) => item.dataset.id)).toEqual([B, A])
    expect(numbers()).toEqual(['1', '2'])
  })

  it('adds an entry and puts the caret into its text', async () => {
    const { tool, field, entries } = editor(marker(A), [{ id: A, text: 'a', url: '' }])
    field.insertAdjacentHTML('beforeend', marker(B))
    tool.add(B)
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(entries()).toHaveLength(2)
    expect(document.activeElement).toBe(entries()[1]!.querySelector('.ce-footnotes__text'))
  })

  it('saves the cleaned text and an http(s) address, or none', () => {
    const { tool, entries } = editor(`${marker(A)}${marker(B)}`, [
      { id: A, text: '', url: '' },
      { id: B, text: '', url: '' },
    ])
    const [first, second] = entries()
    first!.querySelector('.ce-footnotes__text')!.innerHTML = '<b>Книга</b><script>x</script>'
    first!.querySelector<HTMLInputElement>('.ce-footnotes__url')!.value = 'example.test/book'
    second!.querySelector<HTMLInputElement>('.ce-footnotes__url')!.value = 'javascript:alert(1)'
    expect(tool.save()).toEqual({
      items: [
        { id: A, text: '<b>Книга</b>', url: 'https://example.test/book' },
        { id: B, text: '', url: '' },
      ],
    })
  })

  it('shows an error under an address that is not a link', () => {
    const { entries } = editor(marker(A), [{ id: A, text: 'a', url: '' }])
    const url = entries()[0]!.querySelector<HTMLInputElement>('.ce-footnotes__url')!
    url.value = 'не ссылка'
    url.dispatchEvent(new Event('change'))
    expect(entries()[0]!.querySelector('.ce-footnotes__error')!.textContent).toBe(
      'Нужна ссылка вида https://…',
    )
    expect(url.getAttribute('aria-invalid')).toBe('true')
  })

  it('removes an entry with its markers', () => {
    const { field, entries } = editor(`x${marker(A)}y${marker(B)}`, [
      { id: A, text: 'a', url: '' },
      { id: B, text: 'b', url: '' },
    ])
    entries()[0]!.querySelector<HTMLButtonElement>('.ce-footnotes__remove')!.click()
    expect(field.innerHTML).toBe(`xy${marker(B)}`)
    expect(entries().map((item) => item.dataset.id)).toEqual([B])
  })

  it('is read only in the preview: no editing, no removing', () => {
    const { entries } = editor(marker(A), [{ id: A, text: 'a', url: '' }], true)
    expect(entries()[0]!.querySelector<HTMLElement>('.ce-footnotes__text')!.contentEditable).toBe('false')
    expect(entries()[0]!.querySelector('.ce-footnotes__remove')).toBeNull()
  })
})

describe('the document of footnotes', () => {
  it('accepts only absolute http(s) addresses without a user name', () => {
    expect(sourceUrl('https://example.test/a?b=1&c=2')).toBe('https://example.test/a?b=1&c=2')
    expect(sourceUrl('mailto:a@example.test')).toBeNull()
    expect(sourceUrl('https://user@example.test/')).toBeNull()
  })

  it('is put right as the server does: orphan markers and unused entries go, the list is last and in order', () => {
    const blocks = reconcileFootnotes([
      {
        id: 'n',
        type: 'footnotes',
        data: {
          items: [
            { id: A, text: 'a', url: '' },
            { id: B, text: 'b', url: '' },
            { id: C, text: 'c', url: '' },
          ],
        },
      },
      {
        id: 'p',
        type: 'paragraph',
        data: { text: `x${marker(B)} y${marker('0198c0de-1111-7222-8333-944455556669')}` },
      },
      { id: 'l', type: 'list', data: { style: 'ordered', items: [`z${marker(A)}`], levels: [] } },
      { id: 'c', type: 'code', data: { code: marker(C), language: 'plain' } },
    ])
    expect(blocks.map((block) => block.type)).toEqual(['paragraph', 'list', 'code', 'footnotes'])
    expect(blocks[0]!.data.text).toBe(`x${marker(B)} y`)
    expect((blocks[3]!.data.items as { id: string }[]).map((item) => item.id)).toEqual([B, A])
  })

  it('leaves the list out when no marker points to it', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'p', type: 'paragraph', data: { text: 'без сносок' } },
        { id: 'n', type: 'footnotes', data: { items: [{ id: A, text: 'a', url: '' }] } },
      ],
    })
    expect(document.blocks.map((block) => block.type)).toEqual(['paragraph'])
  })

  it('keeps the footnotes of the editor in the saved document', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'p', type: 'paragraph', data: { text: `факт${marker(A)}` } },
        {
          id: 'n',
          type: 'footnotes',
          data: { items: [{ id: A, text: '<i>Книга</i>', url: 'https://example.test/' }] },
        },
      ],
    })
    expect(document.blocks[1]).toEqual({
      id: 'n',
      type: 'footnotes',
      data: { items: [{ id: A, text: '<i>Книга</i>', url: 'https://example.test/' }] },
    })
  })

  it('names the blogs mentioned in a footnote for the editor', () => {
    const blog = '0198c0de-2222-7222-8333-944455556661'
    const labelled = withMentionLabels(
      {
        version: 1,
        blocks: [
          {
            id: 'n',
            type: 'footnotes',
            data: { items: [{ id: A, text: `<a data-mention="${blog}"></a>`, url: '' }] },
          },
        ],
      },
      { [blog]: { id: blog, name: 'Анна', nickname: 'anna' } },
    )
    expect((labelled.blocks[0]!.data as FootnotesData).items[0]!.text).toBe(
      `<a data-mention="${blog}">@Анна</a>`,
    )
  })
})
