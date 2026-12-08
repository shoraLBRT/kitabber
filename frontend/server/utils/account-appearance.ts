// The appearance of the signed-in account for server rendering: the theme (E02-08, ADR-0210) and the reading font and
// size (E02-09, ADR-0230). The site's server remembers them beside the sessions (Redis on the stands, ADR-0024), one
// entry per account and setting: every change goes through this server, so a choice made on one device is known to the
// next page of any other, and two settings saved at once do not overwrite each other. The API is asked only when
// something is not remembered.
// It knows no request, so the unit tests reach it; the callers give the account and the storage.
import type { Storage } from 'unstorage'
import { readingFonts, readingSizes, type Reading } from '../../composables/useReading'
import { themeChoices, type ThemeChoice } from '../../composables/useTheme'

export type Appearance = Reading & { theme: ThemeChoice }

/** How long a choice is remembered after the last page start or change; then one page asks the API again. */
export const appearanceTtlSeconds = 7 * 24 * 60 * 60

const settings = {
  theme: { prefix: 'theme', values: themeChoices },
  readingFont: { prefix: 'reading-font', values: readingFonts },
  readingSize: { prefix: 'reading-size', values: readingSizes },
} as const
const names = Object.keys(settings) as (keyof Appearance)[]

const keyOf = (name: keyof Appearance, accountId: string) =>
  `${settings[name].prefix}:${accountId.toLowerCase()}`

/** The settings of `source` that have a known value. */
function knownOf(source: unknown): Partial<Appearance> {
  const given = (source ?? {}) as Record<string, unknown>
  return Object.fromEntries(
    names
      .filter((name) => (settings[name].values as readonly unknown[]).includes(given[name]))
      .map((name) => [name, given[name]]),
  )
}

/** Remembers what the API has just given or saved. A failure costs a later page one request, nothing else. */
export async function rememberAppearance(
  storage: Storage,
  accountId: string,
  appearance: unknown,
): Promise<void> {
  await Promise.all(
    Object.entries(knownOf(appearance)).map(([name, value]) =>
      storage
        .setItem(keyOf(name as keyof Appearance, accountId), value, { ttl: appearanceTtlSeconds })
        // An older value must not outlive a newer choice for long: every page start remembers it again.
        .catch(() => {}),
    ),
  )
}

/** The account's appearance: the remembered one, else the one `load` gives; null when neither is known. */
export async function accountAppearance(
  storage: Storage,
  accountId: string,
  load: () => Promise<unknown>,
): Promise<Partial<Appearance> | null> {
  const values = await Promise.all(
    names.map((name) => storage.getItem(keyOf(name, accountId)).catch(() => null)),
  )
  const remembered = knownOf(Object.fromEntries(names.map((name, at) => [name, values[at]])))
  if (names.every((name) => name in remembered)) return remembered
  const loaded = knownOf(await load())
  await rememberAppearance(storage, accountId, loaded)
  const appearance = { ...remembered, ...loaded }
  return Object.keys(appearance).length > 0 ? appearance : null
}
