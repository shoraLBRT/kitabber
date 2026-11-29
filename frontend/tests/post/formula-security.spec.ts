import { describe, expect, it } from 'vitest'
import { renderDocumentFormulas, renderFormula, withRenderedFormulas } from '../../utils/formula-render'

// E05-26, ADR-0151: a formula's MathML goes into the page through v-html, and its source is the author's. KaTeX runs
// with trust off, strict, and bounded expansion: no link, picture, class, attribute or script can come out of LaTeX,
// and a macro bomb is cut off at once.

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

  it('cuts a macro bomb off fast', () => {
    const bomb = `${Array.from('abcdefghij', (c, i) => `\\def\\${c}{\\${'abcdefghijk'[i + 1]}\\${'abcdefghijk'[i + 1]}}`).join('')}\\def\\k{xx}\\a\\a\\a\\a`
    const started = performance.now()

    expect(renderFormula(bomb)).toMatchObject({ error: expect.stringContaining('Too many expansions') })
    expect(performance.now() - started).toBeLessThan(500)
  })

  it('refuses a source over the length limit without drawing it', () => {
    expect(renderFormula('x'.repeat(2001))).toMatchObject({ error: expect.stringContaining('2000') })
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
