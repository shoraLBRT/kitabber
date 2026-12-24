import { describe, expect, it } from 'vitest'
import { blockText, toPostDocument } from '../../editor/document'
import { inlineFormulaMaxLength, inlineFormulasMaxCount } from '../../utils/formula'
import { renderDocumentFormulas, renderFormula, withRenderedFormulas } from '../../utils/formula-render'
import { cleanInlineHtml } from '../../utils/inline-html'
import { viewBlocks } from '../../utils/post-blocks'
import { tocEntries } from '../../utils/post-toc'
import { postExcerpt } from '../../utils/seo'
import { postText } from '../../api/posts'

// E05-26b, ADR-0151: a formula in the line of a text is `<span data-formula="">LaTeX</span>`. The site's server draws it
// with the block's renderer and limits; the page shows only that drawing, or the escaped source.

const formula = (source: string) => `<span data-formula="">${source}</span>`
const paragraph = (text: string, more: object = {}) => ({
  version: 1,
  blocks: [{ id: 'p', type: 'paragraph', data: { text, ...more } as Record<string, unknown> }],
})

function page(document: ReturnType<typeof paragraph>): HTMLElement {
  const root = window.document.createElement('div')
  const [block] = viewBlocks(document)
  root.innerHTML = block?.kind === 'paragraph' ? block.html : ''
  return root
}

describe('a formula in the line of a post', () => {
  it('is drawn in the line by the server and shown on the page', () => {
    const document = paragraph(`Энергия <b>${formula('E = mc^2')}</b>, #физика`)

    expect(renderDocumentFormulas(document)).toBe(true)
    const shown = page(document)

    expect(shown.querySelectorAll('b > .formula-inline msup')).toHaveLength(1)
    expect(shown.querySelector('math')!.getAttribute('display')).toBeNull()
    expect(shown.querySelector('.formula-inline')!.getAttribute('data-formula')).toBe('E = mc^2')
    expect(shown.querySelector('a.hashtag')!.textContent).toBe('#физика')
  })

  it('is drawn in every text field: headings, lists, captions, cells, footnotes', () => {
    const x = formula('x')
    const document = {
      version: 1,
      blocks: [
        { id: 'a', type: 'header', data: { text: x, level: 2 } },
        { id: 'b', type: 'list', data: { style: 'unordered', items: [x] } },
        { id: 'c', type: 'quote', data: { text: 'q', caption: x } },
        { id: 'd', type: 'table', data: { withHeadings: false, content: [[x]] } },
      ],
    }
    renderDocumentFormulas(document)

    for (const block of viewBlocks(document)) expect(JSON.stringify(block)).toContain('<math')
  })

  it('shows the escaped source when it does not parse or was not drawn', () => {
    const document = paragraph(formula('\\frac{1}{&lt;img src=x&gt; #abc'))
    renderDocumentFormulas(document)
    const code = page(document).querySelector('code.formula-inline--failed')!

    expect(code.textContent).toBe('\\frac{1}{<img src=x> #abc')
    expect(code.children).toHaveLength(0)
    expect(code.getAttribute('title')).toContain('Формулу не удалось показать')
  })

  it('never shows a drawing the answer brought, only the server’s own', () => {
    const document = paragraph(formula('\\href{javascript:alert(1)}{x}'), {
      formulas: { '\\href{javascript:alert(1)}{x}': '<img src=x onerror=alert(1)>' },
    })
    renderDocumentFormulas(document)

    expect(document.blocks[0]!.data.formulas).toEqual({})
    expect(page(document).querySelector('img, a')).toBeNull()

    const bare = paragraph('текст', { formulas: { x: '<img src=x>' } })
    expect(renderDocumentFormulas(bare)).toBe(true)
    expect(bare.blocks[0]!.data).toEqual({ text: 'текст' })
  })

  it('takes only the server’s own element for a formula', () => {
    expect(cleanInlineHtml('<span>x</span><span class="data-formula">y</span>')).toBe('xy')
    expect(
      cleanInlineHtml('<span data-formula="" onclick="alert(1)"><script>a</script><b>x</b></span>'),
    ).toBe('ax')
  })

  it('is drawn in an answer of the API; the text of a code block is not', async () => {
    const answer = (body: unknown) =>
      new Response(JSON.stringify({ body }), { headers: { 'content-type': 'application/json' } })

    const drawn = await withRenderedFormulas(answer(paragraph(formula('x^2'))))
    expect(await drawn!.text()).toContain('<msup>')
    const code = {
      version: 1,
      blocks: [{ id: 'c', type: 'code', data: { code: formula('x'), language: 'plain' } }],
    }
    expect(await withRenderedFormulas(answer(code))).toBeUndefined()
  })
})

describe('the limits of formulas in the line', () => {
  const inline = (source: string) => renderFormula(source, { inline: true })

  it.each([
    ['\\href{javascript:alert(1)}{x}', '\\href'],
    ['\\url{javascript:alert(1)}', '\\url'],
    ['\\includegraphics{https://example.com/x.png}', '\\includegraphics'],
    // A post draws up to 200 of them, so none may define macros that expand to megabytes.
    ['\\def\\a{x}\\a', '\\def'],
    ['\\gdef\\a{x}\\a', '\\gdef'],
    ['\\newcommand{\\a}{x}\\a', '\\newcommand'],
    ['\\let\\a=x', '\\let'],
    ['\\global\\def\\a{x}', '\\global'],
  ])('refuses %s', (source, command) => {
    expect(inline(source)).toEqual({ error: `${command} is not allowed` })
  })

  it('refuses \\htmlClass and keeps commands that only begin like a definition', () => {
    expect(inline('\\htmlClass{x}{y}')).toMatchObject({ error: expect.any(String) })
    expect(inline('\\left( x \\right)')).toMatchObject({ html: expect.any(String) })
  })

  it('bounds the length, the sizes and the nesting', () => {
    expect(inline('x'.repeat(inlineFormulaMaxLength + 1))).toMatchObject({
      error: expect.stringContaining('500'),
    })
    const rule = inline('\\rule{999em}{999em}')
    expect('html' in rule ? rule.html : '').toContain('width="10em"')
    const nested = inline(`${'{'.repeat(249)}x${'}'.repeat(249)}`)
    expect('html' in nested || 'error' in nested).toBe(true)
  })

  it('draws no more than a document may hold', () => {
    const many = Array.from({ length: inlineFormulasMaxCount + 5 }, (_, i) => formula(`x_{${i}}`)).join(' ')
    const document = paragraph(many)
    renderDocumentFormulas(document)

    expect(Object.keys(document.blocks[0]!.data.formulas as object)).toHaveLength(inlineFormulasMaxCount)
  })

  it('draws the largest document allowed quickly and small', () => {
    // 20 different formulas of 500 characters: the most characters a post may hold.
    const worst = [
      '\\KaTeX',
      '\\iiiint',
      '\\frac12',
      '\\sqrt x',
      '\\TeX ',
      '\\dots ',
      '\\neq ',
      '\\pmod x',
      '\\bra x',
      '\\notin ',
    ]
    const sources = Array.from({ length: 20 }, (_, i) => {
      const unit = worst[i % worst.length]!
      return `${i}${unit.repeat(Math.floor((inlineFormulaMaxLength - 2) / unit.length))}`
    })
    const document = paragraph(sources.map(formula).join(' '))
    const started = performance.now()
    renderDocumentFormulas(document)

    expect(performance.now() - started).toBeLessThan(2000)
    expect(JSON.stringify(document).length).toBeLessThan(2_000_000)
  })
})

describe('readers of the text that do not draw', () => {
  const text = `Пусть ${formula('a &lt; b')} всегда`
  const readable = 'Пусть a < b всегда'

  it('read the source as text', () => {
    const post = { title: null, body: paragraph(text), mentions: {}, repostText: null }
    expect(postExcerpt(post as never, 200)).toBe(readable)
    expect(postText(post as never)).toEqual([readable])
    expect(
      tocEntries({ blocks: [{ id: 'h', type: 'header', data: { text, level: 2 } }] }).map(
        (entry) => entry.text,
      ),
    ).toEqual([readable])
    const saved = toPostDocument({ blocks: [{ id: 'p', type: 'paragraph', data: { text } }] })
    expect(blockText(saved.blocks[0]!)).toBe('Пусть a &lt; b всегда')
  })
})
