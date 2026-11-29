// The «Формула» block (E05-26, ADR-0151): what the browser and the site's server agree on without KaTeX itself. KaTeX
// is in utils/formula-render.ts, which runs only on the site's server: it draws every formula of a post before the page
// or a BFF answer leaves it, and the editor's live preview asks it through server/routes/bff/formula.post.ts. No
// browser ever loads KaTeX.

/** The longest LaTeX source of a formula, in characters: Platform.Modules.Editor BlockSchemas.FormulaMaxLength. */
export const formulaMaxLength = 2000

/** A drawn formula: KaTeX's MathML, or its message (without the «KaTeX parse error» prefix) for a source in error. */
export type FormulaRender = { html: string } | { error: string }
