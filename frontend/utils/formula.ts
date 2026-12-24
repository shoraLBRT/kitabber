// The «Формула» block (E05-26, ADR-0151): what the browser and the site's server agree on without KaTeX itself. KaTeX
// is in utils/formula-render.ts, which runs only on the site's server: it draws every formula of a post before the page
// or a BFF answer leaves it, and the editor's live preview asks it through server/routes/bff/formula.post.ts. No
// browser ever loads KaTeX.

/** The longest LaTeX source of a formula, in characters: Platform.Modules.Editor BlockSchemas.FormulaMaxLength. */
export const formulaMaxLength = 2000

/** The most formula blocks of one document (FormulaBlocks.MaxCount). */
export const formulasMaxCount = 200

/** The longest the sources of a document's formula blocks are together, in characters (FormulaBlocks.MaxTotalLength). */
export const formulasMaxTotal = 20_000

/** A drawn formula: KaTeX's MathML, or its message (without the «KaTeX parse error» prefix) for a source in error. */
export type FormulaRender = { html: string } | { error: string }

// Formulas in the line of a text (E05-26b, ADR-0151): `<span data-formula="">LaTeX</span>` in the inline HTML of
// ADR-0023. Only the source is stored, as text, so whoever strips the tags still reads the formula. The limits are the
// server's (InlineFormulas.cs): every formula of a post is drawn in one answer.

/** The longest source of one formula in the line, in characters (InlineFormulas.MaxLength). */
export const inlineFormulaMaxLength = 500

/** The most formulas in the lines of one document (InlineFormulas.MaxCount). */
export const inlineFormulasMaxCount = 200

/** The longest all their sources are together, in characters (InlineFormulas.MaxTotalLength). */
export const inlineFormulasMaxTotal = 10_000

/** The drawings of a block's formulas in the line by their source, set by the site's server (`data.formulas`). */
export type InlineFormulas = Readonly<Record<string, string>>

/** A source on one line, as the server keeps it: white space runs are one space, control characters go. */
export function normalizeFormula(source: string): string {
  return source
    .replace(/\s+/g, ' ')
    .replace(/\p{Cc}/gu, '')
    .trim()
}

/** True for the tag of a formula in the line: a `span` with `data-formula`. */
export function isFormulaTag(tag: string): boolean {
  return /^<span\s(?:[^>]*\s)?data-formula(?=[\s=/>])/i.test(tag)
}
