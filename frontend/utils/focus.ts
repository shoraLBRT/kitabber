// Keyboard focus helpers for the UI components (E02-04, ADR-0013).
import { nextTick } from 'vue'

const selector = [
  'a[href]',
  'button:not([disabled])',
  'input:not([disabled]):not([type="hidden"])',
  'select:not([disabled])',
  'textarea:not([disabled])',
  '[tabindex]:not([tabindex="-1"])',
  '[contenteditable="true"]',
].join(',')

/** Tab comes to the chosen one of a group of radio buttons and passes the others by. */
function skippedRadio(el: HTMLElement, all: HTMLElement[]): boolean {
  if (!(el instanceof HTMLInputElement) || el.type !== 'radio' || el.checked) return false
  return all.some((other) => other instanceof HTMLInputElement && other.name === el.name && other.checked)
}

/**
 * Elements inside the container that Tab reaches, in document order. One that is not drawn (a button of the phone's
 * layout on a desktop) is not among them: as the last of a dialog it would let Tab out to the page behind.
 */
export function focusableIn(container: HTMLElement): HTMLElement[] {
  const all = [...container.querySelectorAll<HTMLElement>(selector)]
  return all.filter(
    (el) =>
      !el.closest('[hidden], [inert]') &&
      (el.tabIndex >= 0 || el.isContentEditable) &&
      el.checkVisibility?.({ visibilityProperty: true }) !== false &&
      !skippedRadio(el, all),
  )
}

/**
 * Gives the focus to the first match when the change just made took the focused control away (a button that
 * folds its own branch, a form that closes): otherwise it falls to the page and the person starts from its top. A
 * focus that is somewhere already is left there. Called right after the change; the redraw is awaited here.
 */
export async function keepFocus(root: Element | null | undefined, selector: string): Promise<void> {
  await nextTick()
  if (document.activeElement && document.activeElement !== document.body) return
  root?.querySelector<HTMLElement>(selector)?.focus({ preventScroll: true })
}

/** Keeps Tab and Shift+Tab inside the container (modal dialog focus trap). */
export function trapTab(event: KeyboardEvent, container: HTMLElement): void {
  if (event.key !== 'Tab') return
  const items = focusableIn(container)
  if (items.length === 0) {
    event.preventDefault()
    container.focus()
    return
  }
  const first = items[0]!
  const last = items[items.length - 1]!
  const active = document.activeElement
  if (event.shiftKey && (active === first || !container.contains(active))) {
    event.preventDefault()
    last.focus()
  } else if (!event.shiftKey && (active === last || !container.contains(active))) {
    event.preventDefault()
    first.focus()
  }
}

/** Index of the next enabled item in a roving list, wrapping around; -1 when every item is disabled. */
export function nextIndex(
  from: number,
  step: 1 | -1,
  count: number,
  disabled: (index: number) => boolean,
): number {
  for (let i = 1; i <= count; i++) {
    const index = (((from + step * i) % count) + count) % count
    if (!disabled(index)) return index
  }
  return -1
}
