// The live preview of the editor's «Формула» block (E05-26, ADR-0151): the site's server draws the author's LaTeX with
// the function that draws the post page, so the preview is what readers will see and KaTeX never ships to a browser.
// Only a signed-in person writes posts; the source is bounded by its length and by what renderFormula refuses.
//
// `{ latex }` is the source of a formula block; `{ inline }` the sources of formulas in the line of a text (E05-26b),
// drawn in one answer: the editor asks for all it shows at once, within the limits of a document.
import {
  formulaMaxLength,
  inlineFormulasMaxCount,
  inlineFormulasMaxTotal,
  type FormulaRender,
} from '~/utils/formula'
import { renderFormula } from '~/utils/formula-render'

export default defineEventHandler(async (event): Promise<FormulaRender | FormulaRender[]> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to write formulas' })
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  if (Array.isArray(body.inline)) {
    const sources = body.inline.map((source: unknown) => (typeof source === 'string' ? source : ''))
    const length = sources.reduce((sum, source) => sum + source.length, 0)
    if (sources.length > inlineFormulasMaxCount || length > inlineFormulasMaxTotal)
      throw createError({ statusCode: 400, message: 'Too many formulas' })
    return sources.map((source) => renderFormula(source, { inline: true }))
  }
  const latex = typeof body.latex === 'string' ? body.latex : ''
  if (latex.length > formulaMaxLength)
    throw createError({ statusCode: 400, message: 'The formula is too long' })
  return renderFormula(latex)
})
