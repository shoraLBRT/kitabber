// The reading font and text size of «Основные» in the settings (E02-09, FR-UI, ADR-0230). The choice belongs to the
// account: the server renders it on <html> (plugins/theme.server.ts), so the text has its font and size from the first
// paint, and brand/tokens.css turns the attributes into --font-family-reading and --font-size-reading. Nothing is kept
// in the browser; a guest reads with the defaults, which have no attribute. The values are names of tokens only.
import { reactive, readonly } from 'vue'

export const readingFonts = ['sans', 'serif'] as const
export type ReadingFont = (typeof readingFonts)[number]

export const readingSizes = ['small', 'medium', 'large', 'xlarge'] as const
export type ReadingSize = (typeof readingSizes)[number]

export interface Reading {
  readingFont: ReadingFont
  readingSize: ReadingSize
}

export const readingDefaults: Readonly<Reading> = { readingFont: 'sans', readingSize: 'medium' }

/** The choice in the given settings; a value that is not a token is the default. */
export function readingOf(
  settings: { readingFont?: unknown; readingSize?: unknown } | null | undefined,
): Reading {
  const font = settings?.readingFont as ReadingFont
  const size = settings?.readingSize as ReadingSize
  return {
    readingFont: readingFonts.includes(font) ? font : readingDefaults.readingFont,
    readingSize: readingSizes.includes(size) ? size : readingDefaults.readingSize,
  }
}

/** The attributes of <html> for a choice: the defaults have none. */
export function readingAttributes(reading: Reading): Record<string, string> {
  return {
    ...(reading.readingFont === readingDefaults.readingFont
      ? {}
      : { 'data-reading-font': reading.readingFont }),
    ...(reading.readingSize === readingDefaults.readingSize
      ? {}
      : { 'data-reading-size': reading.readingSize }),
  }
}

const choice = reactive<Reading>({ ...readingDefaults })
let saver: ((change: Partial<Reading>) => Promise<boolean>) | null = null

/** Puts the choice on the page: the one the page came with, the one read from the account, or a new one. */
export function applyReading(value: Partial<Reading>): void {
  Object.assign(choice, value)
  if (typeof document === 'undefined') return
  const attributes = readingAttributes(choice)
  for (const name of ['data-reading-font', 'data-reading-size']) {
    const wanted = attributes[name]
    if (wanted) document.documentElement.setAttribute(name, wanted)
    else document.documentElement.removeAttribute(name)
  }
}

/**
 * Applies one new choice at once and saves it to the account. Resolves to whether it held: `false` when it was not
 * saved, and then the previous value is back unless the person has already picked another.
 */
export async function setReading<K extends keyof Reading>(key: K, value: Reading[K]): Promise<boolean> {
  const before = choice[key]
  if (value === before) return true
  applyReading({ [key]: value })
  const saved = saver ? await saver({ [key]: value }) : false
  if (!saved && choice[key] === value) applyReading({ [key]: before })
  return saved
}

/** Where a new choice is saved: the settings of the signed-in account, `null` for none. */
export function saveReadingWith(save: ((change: Partial<Reading>) => Promise<boolean>) | null): void {
  saver = save
}

export function useReading() {
  return { reading: readonly(choice), setReading }
}

/** Test hook: the defaults and no saver between tests. */
export function resetReadingForTests(): void {
  saver = null
  applyReading(readingDefaults)
}
