// The theme the server rendered the page with (E02-08, ADR-0210): the account's, or null when only the browser knows
// the choice (a guest, or an account whose settings could not be read).
import type { ThemeChoice } from './useTheme'

export function useRenderedTheme() {
  return useState<ThemeChoice | null>('theme', () => null)
}
