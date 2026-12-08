// The reading font and size the server rendered the page with (E02-09, ADR-0230), or null for a guest.
import type { Reading } from './useReading'

export function useRenderedReading() {
  return useState<Reading | null>('reading', () => null)
}
