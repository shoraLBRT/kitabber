// The theme of the signed-in account for server rendering (E02-08, ADR-0210). The site's server remembers it beside the
// sessions (Redis on the stands, ADR-0024), one entry per account: every change goes through this server, so a choice
// made on one device is known to the next page of any other. The API is asked only when nothing is remembered.
// It knows no request, so the unit tests reach it; the callers give the account and the storage.
import type { Storage } from 'unstorage'
import { themeChoices, type ThemeChoice } from '../../composables/useTheme'

/** How long a theme is remembered after the last page start or change; then one page asks the API again. */
export const themeTtlSeconds = 7 * 24 * 60 * 60

const keyOf = (accountId: string) => `theme:${accountId.toLowerCase()}`

const known = (value: unknown): value is ThemeChoice => themeChoices.includes(value as ThemeChoice)

/** Remembers the theme the API has just given or saved. A failure costs a later page one request, nothing else. */
export async function rememberTheme(storage: Storage, accountId: string, theme: unknown): Promise<void> {
  if (!known(theme)) return
  try {
    await storage.setItem(keyOf(accountId), theme, { ttl: themeTtlSeconds })
  } catch {
    // An older value must not outlive a newer choice for long: every page start remembers it again.
  }
}

/** The account's theme: the remembered one, else the one `load` gives; null when neither is known. */
export async function accountTheme(
  storage: Storage,
  accountId: string,
  load: () => Promise<unknown>,
): Promise<ThemeChoice | null> {
  const remembered = await storage.getItem(keyOf(accountId)).catch(() => null)
  if (known(remembered)) return remembered
  const theme = await load()
  if (!known(theme)) return null
  await rememberTheme(storage, accountId, theme)
  return theme
}
