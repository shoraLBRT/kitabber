import { describe, expect, it, vi } from 'vitest'
import {
  formulaMaxLength,
  formulasMaxCount,
  formulasMaxTotal,
  inlineFormulaMaxLength,
  inlineFormulasMaxTotal,
} from '../../utils/formula'
import { renderDocumentFormulas, renderFormula, withRenderedFormulas } from '../../utils/formula-render'

// E05-26, ADR-0151: a formula's MathML goes into the page through v-html, and its source is the author's. KaTeX runs
// with trust off and strict: no link, picture, class, attribute or script can come out of LaTeX. A formula block has the
// same limits as formulas in the line (E05-26c): one formula and a whole document.

function html(latex: string): string {
  const result = renderFormula(latex)
  return 'html' in result ? result.html : ''
}

function parsed(markup: string): HTMLElement {
  const root = document.createElement('div')
  root.innerHTML = markup
  return root
}

// Attributes that could run a script, load something or point anywhere: event handlers, links and sources, styles.
function unsafeAttributes(root: HTMLElement): string[] {
  return [...root.querySelectorAll('*')].flatMap((element) =>
    element
      .getAttributeNames()
      .filter((name) => /^on|^(href|src|xlink:href|style|action|formaction)$/i.test(name))
      .map((name) => `${element.tagName}[${name}]`),
  )
}

describe('formula security', () => {
  it.each([
    ['\\href{javascript:alert(1)}{x}', '\\href'],
    ['\\url{javascript:alert(1)}', '\\url'],
    ['\\includegraphics{https://example.com/x.png}', '\\includegraphics'],
  ])('refuses %s as an error and draws nothing', (latex, command) => {
    expect(renderFormula(latex)).toEqual({ error: `${command} is not allowed` })
  })

  it.each([
    '\\htmlClass{x}{y}',
    '\\htmlId{x}{y}',
    '\\htmlStyle{color:red}{y}',
    '\\htmlData{onclick=alert(1)}{y}',
  ])('refuses the HTML extension %s', (latex) => {
    expect(renderFormula(latex)).toMatchObject({ error: expect.stringMatching(/HTML extension|not allowed/) })
  })

  it('escapes raw markup in the source', () => {
    const drawn = parsed(html('<script>alert(1)</script><img src=x onerror=alert(2)>'))

    expect(drawn.querySelector('script, img')).toBeNull()
    expect(drawn.querySelector('annotation')?.textContent).toBe(
      '<script>alert(1)</script><img src=x onerror=alert(2)>',
    )
    expect(unsafeAttributes(drawn)).toEqual([])
  })

  it('makes no link, event handler, class or id from any source', () => {
    for (const latex of [
      '\\text{<a href="javascript:alert(1)">x</a>}',
      '\\mathrm{onload}',
      '\\color{red}{x}',
    ]) {
      const drawn = parsed(html(latex))

      expect(drawn.querySelector('math')).not.toBeNull()
      expect(drawn.querySelector('a, script, img, iframe, [href], [src], [id]')).toBeNull()
      expect(unsafeAttributes(drawn)).toEqual([])
      expect([...drawn.querySelectorAll('[class]')].map((element) => element.getAttribute('class'))).toEqual([
        'katex',
      ])
    }
  })

  it.each([
    ['\\def\\a{x}\\a', '\\def'],
    ['\\gdef\\a{x}\\a', '\\gdef'],
    ['\\newcommand{\\a}{x}\\a', '\\newcommand'],
    ['\\let\\a=x', '\\let'],
    ['\\global\\def\\a{x}', '\\global'],
    ['\\message{x}', '\\message'],
    ['\\errmessage{x}', '\\errmessage'],
    ['\\show\\a', '\\show'],
  ])('refuses %s in a block and in the line', (latex, command) => {
    const written = vi.spyOn(console, 'log')
    const failed = vi.spyOn(console, 'error')

    expect(renderFormula(latex)).toEqual({ error: `${command} is not allowed` })
    expect(renderFormula(latex, { inline: true })).toEqual({ error: `${command} is not allowed` })
    expect(written).not.toHaveBeenCalled()
    expect(failed).not.toHaveBeenCalled()
  })

  it.each([
    '\\begin{alignedat}{100}x\\end{alignedat}',
    '\\begin {alignedat} { 100 } x\\end{alignedat}',
    '\\begin{alignat*}{1e2}x\\end{alignat*}',
    '\\begin{alignedat}%\n{100}x\\end{alignedat}',
    '\\begin{aligned\\empty at}{2}x\\end{alignedat}',
  ])('takes an environment and its columns only as written and up to 99: %s', (latex) => {
    expect(renderFormula(latex)).toEqual({ error: expect.stringContaining('up to 99') })
    expect(renderFormula(latex, { inline: true })).toEqual({ error: expect.stringContaining('up to 99') })
  })

  it.each([
    '\\begin{alignedat}{2}a &= b & c &= d\\end{alignedat}',
    '\\begin{alignat*}{12}\n a &= b\n\\end{alignat*}',
    '\\begin{aligned}\n  a &= b \\\\\n  x &< y\n\\end{aligned}',
    '\\begin {pmatrix} a & b \\\\ c & d \\end {pmatrix}',
    '\\begin{array}{c|c} a & b \\end{array}',
    '\\begin{cases} 1 \\\\ 2 \\end{cases}',
  ])('draws %s', (latex) => {
    expect(renderFormula(latex)).toEqual({ html: expect.stringContaining('<mtable') })
  })

  it('refuses a source over the length limit without drawing it', () => {
    expect(renderFormula('x'.repeat(2001))).toMatchObject({ error: expect.stringContaining('2000') })
  })

  const blocks = (sources: string[]) => ({
    version: 1,
    blocks: sources.map((latex, i) => ({
      id: `f${i}`,
      type: 'formula',
      data: { latex } as { latex: string; html?: string },
    })),
  })
  const drawnOf = (document: ReturnType<typeof blocks>) =>
    document.blocks.filter((block) => block.data.html !== '').length

  it('draws no more blocks than a document may hold and leaves the rest as their source', () => {
    const many = blocks(Array.from({ length: formulasMaxCount + 5 }, () => 'x'))
    renderDocumentFormulas(many)
    expect(drawnOf(many)).toBe(formulasMaxCount)
    expect(many.blocks.at(-1)!.data).toEqual({ latex: 'x', html: '' })

    const fit = formulasMaxTotal / formulaMaxLength
    const long = blocks(Array.from({ length: fit + 3 }, () => 'x'.repeat(formulaMaxLength)))
    renderDocumentFormulas(long)
    expect(drawnOf(long)).toBe(fit)
  })

  it('counts every document of an answer on its own', () => {
    const answer = [blocks(Array(formulasMaxCount).fill('x')), blocks(['x'])]
    renderDocumentFormulas(answer)

    expect(answer.map(drawnOf)).toEqual([formulasMaxCount, 1])
  })

  it('bounds the size of the largest document allowed', () => {
    const source = (length: number, i: number) => {
      const cells = '&'.repeat(length - 30 - String(i).length)
      return `\\begin{aligned}${i}${cells}\\end{aligned}`.padEnd(length, 'x')
    }
    const document = blocks(
      Array.from({ length: formulasMaxTotal / formulaMaxLength }, (_, i) => source(formulaMaxLength, i)),
    )
    const lines = Array.from(
      { length: inlineFormulasMaxTotal / inlineFormulaMaxLength },
      (_, i) => `<span data-formula="">${source(inlineFormulaMaxLength, i).replaceAll('&', '&amp;')}</span>`,
    )
    const text = { id: 'p', type: 'paragraph', data: { text: lines.join(' ') } }
    const post = { version: 1, blocks: [...document.blocks, text] }
    renderDocumentFormulas(post)

    expect(drawnOf(document)).toBe(document.blocks.length)
    expect(Object.keys((text.data as { formulas?: object }).formulas!)).toHaveLength(lines.length)
    const size = JSON.stringify(post).length
    expect(size).toBeGreaterThan(1_000_000)
    expect(size).toBeLessThan(5_000_000)
  })

  it('overwrites any drawing an answer brings, so the MathML is only ever the server’s own', () => {
    const answer = {
      items: [
        {
          body: {
            version: 1,
            blocks: [
              { id: 'a', type: 'formula', data: { latex: 'x', html: '<img src=x onerror=alert(1)>' } },
              {
                id: 'b',
                type: 'formula',
                data: { latex: '\\href{javascript:x}{y}', html: '<script>1</script>' },
              },
              { id: 'c', type: 'paragraph', data: { text: 'formula' } },
            ],
          },
        },
      ],
    }

    expect(renderDocumentFormulas(answer)).toBe(true)
    const [a, b, c] = answer.items[0]!.body.blocks
    expect(a!.data.html).toContain('<math')
    expect(a!.data.html).not.toContain('<img')
    expect(b!.data.html).toBe('')
    expect(c!.data).toEqual({ text: 'formula' })
  })

  it('draws the formulas of a JSON answer of the API and leaves other answers alone', async () => {
    const body = { version: 1, blocks: [{ id: 'a', type: 'formula', data: { latex: 'x^2' } }] }
    const json = (value: unknown, status = 200) =>
      new Response(JSON.stringify(value), {
        status,
        headers: { 'content-type': 'application/json', 'content-length': '1' },
      })

    const drawn = await withRenderedFormulas(json({ body }))
    expect(drawn?.headers.has('content-length')).toBe(false)
    expect(((await drawn!.json()) as { body: typeof body }).body.blocks[0]!.data).toMatchObject({
      latex: 'x^2',
      html: expect.stringContaining('<msup>'),
    })

    expect(await withRenderedFormulas(json({ body: { blocks: [] } }))).toBeUndefined()
    expect(await withRenderedFormulas(json({ body }, 404))).toBeUndefined()
    expect(
      await withRenderedFormulas(new Response('"formula"', { headers: { 'content-type': 'text/plain' } })),
    ).toBeUndefined()
  })
})
