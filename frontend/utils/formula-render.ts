// Drawing LaTeX with KaTeX (E05-26, ADR-0151), on the site's server only: for the post page and the editor's preview.
// The output is MathML only: browsers draw MathML Core themselves, so no KaTeX stylesheet, fonts or script reach the
// reader. The settings are the security of the block, since the source is the author's:
// - `trust` refuses every command that makes a link, a picture, a class, an id, a style or an attribute (\href, \url,
//   \includegraphics, \htmlClass…); a refused command is an error to the author, not red text;
// - `strict: 'error'` makes LaTeX-incompatible input an error (except letters such as Cyrillic in math mode, which
//   KaTeX draws as text);
// - `maxExpand` cuts macro expansion off at 1000 steps; `maxSize` keeps \rule and spaces within 10em;
// - what KaTeX has no setting for is refused before it reads the source (`refusal` below);
// - `throwOnError` turns every parse error into an exception, shown to the author and never drawn for a reader.
// KaTeX escapes the source itself: `<script>` in a formula is the operators < and > and letters.
import katex, { type KatexOptions } from 'katex'
import {
  formulaMaxLength,
  formulasMaxCount,
  formulasMaxTotal,
  inlineFormulaMaxLength,
  inlineFormulasMaxCount,
  inlineFormulasMaxTotal,
  type FormulaRender,
} from './formula'
import { decodeEntities } from './inline-html'

/** The most macro expansions of one formula (KaTeX's default is 1000 too, written down to keep it). */
export const formulaMaxExpand = 1000

/** The largest size of \rule, spaces and boxes, in em. */
export const formulaMaxSize = 10

// A formula defines no macros, so the size of its drawing is bounded by the length of its source, and has only commands
// that draw. The check is on the text as it stands, on purpose stricter than TeX: after a line break,
// `\\let` is refused too.
const refusedCommand =
  /\\(?:[egx]?def|let|futurelet|global|long|newcommand|renewcommand|providecommand|message|errmessage|show)(?![a-zA-Z])/

// An environment is named literally, and one that takes a number of columns takes at most two digits of it, literally
// too.
const refusedEnvironment =
  /\\begin(?![a-zA-Z])(?![ \t\r\n]*\{(?:(?!align(?:ed)?at)[a-zA-Z]+\*?|align(?:ed)?at\*?\}[ \t\r\n]*\{[ \t\r\n]*\d{1,2}[ \t\r\n]*)\})/

/** Why a source is not given to KaTeX at all; undefined for one that is. */
function refusal(latex: string): string | undefined {
  const command = refusedCommand.exec(latex)
  if (command) return `${command[0]} is not allowed`
  if (refusedEnvironment.test(latex))
    return '\\begin needs the name of an environment, and alignat a number of columns up to 99'
  return undefined
}

/**
 * Draws a formula — a display formula on its own line, or with `inline` one in the line of a text (E05-26b); the KaTeX
 * message (without its prefix) for an error.
 */
export function renderFormula(latex: string, { inline = false } = {}): FormulaRender {
  const longest = inline ? inlineFormulaMaxLength : formulaMaxLength
  if (latex.length > longest) return { error: `The formula is longer than ${longest} characters` }
  const reason = refusal(latex)
  if (reason) return { error: reason }
  const refused: string[] = []
  const options: KatexOptions = {
    output: 'mathml',
    displayMode: !inline,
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

// A formula in the line exactly as the server stores it (InlineFormulas.cs): an empty attribute, the escaped source.
const stored = /<span data-formula="">([^<]*)<\/span>/g

/** The sources of the formulas in the line in every string of a block's data. */
function inlineSources(value: Json | undefined): string[] {
  if (typeof value === 'string')
    return Array.from(value.matchAll(stored), (match) => decodeEntities(match[1]!))
  if (value === null || typeof value !== 'object') return []
  return Object.values(value).flatMap(inlineSources)
}

/**
 * Draws every formula of every block document in an API answer (ADR-0151). A formula block gets `data.html`: the MathML,
 * or '' when the source does not parse or is over the limits of a document. A block with formulas in its text (E05-26b) gets `data.formulas`: the MathML by
 * source; one that does not parse, or is over the limits of a document, is not there. Whatever `html` and `formulas`
 * the answer held is overwritten, so a drawing is only ever this function's. A source seen twice is drawn once.
 * Returns whether anything was changed.
 */
export function renderDocumentFormulas(value: unknown): boolean {
  const drawn = new Map<string, string>()
  let found = false
  const inlineDrawn = new Map<string, string>()
  const drawInline = (sources: string[], used: { count: number; length: number }) => {
    const formulas: Record<string, string> = {}
    for (const latex of sources) {
      used.count += 1
      used.length += latex.length
      if (used.count > inlineFormulasMaxCount || used.length > inlineFormulasMaxTotal) break
      let html = inlineDrawn.get(latex)
      if (html === undefined) {
        const result = renderFormula(latex, { inline: true })
        html = 'html' in result ? result.html : ''
        inlineDrawn.set(latex, html)
      }
      // A source that is a name of an object's own machinery, `__proto__`, never draws: it is a syntax error.
      if (html !== '') formulas[latex] = html
    }
    return formulas
  }
  const visit = (node: Json) => {
    if (Array.isArray(node)) {
      node.forEach(visit)
      return
    }
    if (node === null || typeof node !== 'object') return
    if (Array.isArray(node.blocks)) {
      const used = { count: 0, length: 0 }
      const usedBlocks = { count: 0, length: 0 }
      for (const block of node.blocks) {
        if (!block || typeof block !== 'object' || Array.isArray(block)) continue
        const data = block.data
        if (!data || typeof data !== 'object' || Array.isArray(data)) continue
        if ('formulas' in data) {
          delete data.formulas
          found = true
        }
        // The text of a code block is code, whatever markup it shows.
        const sources = block.type === 'code' ? [] : inlineSources(data)
        if (sources.length > 0) {
          data.formulas = drawInline(sources, used)
          found = true
        }
        if (block.type !== 'formula') continue
        const latex = typeof data.latex === 'string' ? data.latex : ''
        usedBlocks.count += 1
        usedBlocks.length += latex.length
        const over = usedBlocks.count > formulasMaxCount || usedBlocks.length > formulasMaxTotal
        let html = over ? '' : drawn.get(latex)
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
 * as it is: not JSON, or no formula in it.
 */
export async function withRenderedFormulas(response: Response): Promise<Response | undefined> {
  if (!response.ok || !(response.headers.get('content-type') ?? '').includes('json')) return undefined
  const text = await response.clone().text()
  if (!/"formulas?"|data-formula/.test(text)) return undefined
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
