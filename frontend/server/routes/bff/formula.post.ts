// The live preview of the editor's «Формула» block (E05-26, ADR-0151): the site's server draws the author's LaTeX with
// the function that draws the post page, so the preview is what readers will see and KaTeX never ships to a browser.
// Only a signed-in person writes posts; the source is bounded by its length and KaTeX's expansion limit.
import { formulaMaxLength, type FormulaRender } from '~/utils/formula'
import { renderFormula } from '~/utils/formula-render'

export default defineEventHandler(async (event): Promise<FormulaRender> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to write formulas' })
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const latex = typeof body.latex === 'string' ? body.latex : ''
  if (latex.length > formulaMaxLength)
    throw createError({ statusCode: 400, message: 'The formula is too long' })
  return renderFormula(latex)
})
