// The shape of a table block (E05-28, ADR-0153), shared by the editor and the post page: rows of cells in inline HTML,
// every row with the same number of cells. The limits are the server's (BlockSchemas.Table…).

/** The most columns of a table (BlockSchemas.TableMaxColumns). */
export const tableMaxColumns = 20

/** The most rows of a table (BlockSchemas.TableMaxRows). */
export const tableMaxRows = 200

/** The longest text of all the cells together, in characters a reader sees (BlockSchemas.TableMaxTextLength). */
export const tableMaxTextLength = 20_000

/**
 * Rows of strings in the table's shape: at most tableMaxRows rows of at most tableMaxColumns cells, a short row padded
 * with empty cells to the widest one (ADR-0153: the server refuses a ragged table, the client never sends one); a cell
 * that is not a string is empty. Anything that is not rows gives no rows.
 */
export function normalizeTable(value: unknown): string[][] {
  if (!Array.isArray(value)) return []
  const rows = value
    .slice(0, tableMaxRows)
    .filter((row): row is unknown[] => Array.isArray(row))
    .map((row) => row.slice(0, tableMaxColumns).map((cell) => (typeof cell === 'string' ? cell : '')))
  const width = Math.max(0, ...rows.map((row) => row.length))
  if (width === 0) return []
  return rows.map((row) => [...row, ...Array<string>(width - row.length).fill('')])
}

/** The text a reader sees in a cell of inline HTML: without tags, a line break as one character, entities as one. */
export function cellTextLength(html: string): number {
  return html
    .replace(/<br\s*\/?>/gi, '\n')
    .replace(/<[^>]*>/g, '')
    .replace(/&(?:#\d+|#x[0-9a-f]+|[a-z]+);/gi, ' ').length
}
