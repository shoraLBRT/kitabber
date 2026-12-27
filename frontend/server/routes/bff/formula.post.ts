// The live preview of the editor's «Формула» block (E05-26, ADR-0151): the site's server draws the author's LaTeX with
// the function that draws the post page, so the preview is what readers will see and KaTeX never ships to a browser.
// Only a signed-in person writes posts; the source is bounded by its length and by what renderFormula refuses.
//
// `{ latex }` is the source of a formula block; `{ inline }` the sources of formulas in the line of a text (E05-26b),
// drawn in one answer: the editor asks for all it shows at once, within the limits of a document.
import type { H3Event } from 'h3'
import {
  formulaMaxLength,
  inlineFormulasMaxCount,
  inlineFormulasMaxTotal,
  type FormulaRender,
} from '~/utils/formula'
import { renderFormula } from '~/utils/formula-render'
import { RateBudget } from '../../utils/rate-budget'

// Characters of LaTeX a person has drawn in a minute. A whole document is 20 000 of each kind (ADR-0151), typing asks
// for one formula at a time; a request costs at least `leastCost`, however short.
const budget = new RateBudget(300_000)
const leastCost = 100

function spend(event: H3Event, person: string, length: number) {
  if (budget.take(person, Math.max(leastCost, length))) return
  setResponseHeader(event, 'retry-after', budget.retryAfter())
  throw createError({ statusCode: 429, message: 'Too many formula previews' })
}

export default defineEventHandler(async (event): Promise<FormulaRender | FormulaRender[]> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const person = event.context.auth?.accountId
  if (!person) throw createError({ statusCode: 401, message: 'Sign in to write formulas' })
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  if (Array.isArray(body.inline)) {
    const sources = body.inline.map((source: unknown) => (typeof source === 'string' ? source : ''))
    const length = sources.reduce((sum, source) => sum + source.length, 0)
    if (sources.length > inlineFormulasMaxCount || length > inlineFormulasMaxTotal)
      throw createError({ statusCode: 400, message: 'Too many formulas' })
    spend(event, person, length)
    return sources.map((source) => renderFormula(source, { inline: true }))
  }
  const latex = typeof body.latex === 'string' ? body.latex : ''
  if (latex.length > formulaMaxLength)
    throw createError({ statusCode: 400, message: 'The formula is too long' })
  spend(event, person, latex.length)
  return renderFormula(latex)
})
