// Drawing LaTeX with KaTeX (E05-26, ADR-0151), on the site's server only: for the post page and the editor's preview.
// The output is MathML only: browsers draw MathML Core themselves, so no KaTeX stylesheet, fonts or script reach the
// reader. The settings are the security of the block, since the source is the author's:
// - `trust` refuses every command that makes a link, a picture, a class, an id, a style or an attribute (\href, \url,
//   \includegraphics, \htmlClass…); a refused command is an error to the author, not red text;
// - `strict: 'error'` makes LaTeX-incompatible input an error (except letters such as Cyrillic in math mode, which
//   KaTeX draws as text);
// - `maxExpand` cuts macro expansion off at 1000 steps, so a macro bomb fails at once; `maxSize` keeps \rule and
//   spaces within 10em;
// - `throwOnError` turns every parse error into an exception, shown to the author and never drawn for a reader.
// KaTeX escapes the source itself: `<script>` in a formula is the operators < and > and letters.
import katex, { type KatexOptions } from 'katex'
import { formulaMaxLength, type FormulaRender } from './formula'

/** The most macro expansions of one formula (KaTeX's default is 1000 too, written down to keep it). */
export const formulaMaxExpand = 1000

/** The largest size of \rule, spaces and boxes, in em. */
export const formulaMaxSize = 10

/** Draws a formula as a display formula on its own line; the KaTeX message (without its prefix) for an error. */
export function renderFormula(latex: string): FormulaRender {
  if (latex.length > formulaMaxLength)
    return { error: `The formula is longer than ${formulaMaxLength} characters` }
  const refused: string[] = []
  const options: KatexOptions = {
    output: 'mathml',
    displayMode: true,
    throwOnError: true,
    trust: (context) => {
      refused.push(context.command)
      return false
    },
    strict: (code: string) => (code === 'unicodeTextInMathMode' ? 'ignore' : 'error'),
    maxExpand: formulaMaxExpand,
    maxSize: formulaMaxSize,
  }
  try {
    const html = katex.renderToString(latex, options)
    if (refused.length > 0) return { error: `${refused[0]} is not allowed` }
    return { html }
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error)
    return { error: message.replace(/^KaTeX parse error:\s*/, '') }
  }
}

type Json = null | boolean | number | string | Json[] | { [key: string]: Json }

/**
 * Draws every formula block of every block document in an API answer (ADR-0151): `data.html` is set to the MathML, or
 * to '' when the source does not parse. Whatever `html` the answer held is overwritten, so a drawing is only ever this
 * function's. A source seen twice is drawn once. Returns whether anything was drawn.
 */
export function renderDocumentFormulas(value: unknown): boolean {
  const drawn = new Map<string, string>()
  let found = false
  const visit = (node: Json) => {
    if (Array.isArray(node)) {
      node.forEach(visit)
      return
    }
    if (node === null || typeof node !== 'object') return
    if (Array.isArray(node.blocks)) {
      for (const block of node.blocks) {
        if (!block || typeof block !== 'object' || Array.isArray(block) || block.type !== 'formula') continue
        const data = block.data
        if (!data || typeof data !== 'object' || Array.isArray(data)) continue
        const latex = typeof data.latex === 'string' ? data.latex : ''
        let html = drawn.get(latex)
        if (html === undefined) {
          const result = renderFormula(latex)
          html = 'html' in result ? result.html : ''
          drawn.set(latex, html)
        }
        data.html = html
        found = true
      }
    }
    Object.values(node).forEach(visit)
  }
  visit(value as Json)
  return found
}

/**
 * The API answer with its formulas drawn (the site's server's API client, api/client.ts); `undefined` keeps the answer
 * as it is: not JSON, or no formula block in it.
 */
export async function withRenderedFormulas(response: Response): Promise<Response | undefined> {
  if (!response.ok || !(response.headers.get('content-type') ?? '').includes('json')) return undefined
  const text = await response.clone().text()
  if (!text.includes('"formula"')) return undefined
  let body: unknown
  try {
    body = JSON.parse(text)
  } catch {
    return undefined
  }
  if (!renderDocumentFormulas(body)) return undefined
  const headers = new Headers(response.headers)
  headers.delete('content-length')
  headers.delete('content-encoding')
  return new Response(JSON.stringify(body), {
    status: response.status,
    statusText: response.statusText,
    headers,
  })
}
