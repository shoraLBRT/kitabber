import AxeBuilder from '@axe-core/playwright'
import { expect, type Locator, type Page } from '@playwright/test'

// The checks of e2e/accessibility.spec.ts and e2e/keyboard.spec.ts (E02-11, docs/TESTING.md). Each gives the problems it
// finds as short lines, so a test says `toEqual([])` and a failure reads as a list.

const wcag = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']

/**
 * axe: WCAG 2.1 A and AA in the light theme, and the contrast again in the dark one, which changes nothing but colours.
 * The theme is set on <html> alone, so no account and no browser remembers it.
 */
export async function axeProblems(page: Page): Promise<string[]> {
  const problems: string[] = []
  for (const theme of ['light', 'dark'] as const) {
    await page.evaluate(async (value) => {
      document.documentElement.dataset.theme = value
      // axe measures the colours as they are now: a fade must be over. A spinner never is.
      const fades = document
        .getAnimations()
        .filter((animation) => animation.effect?.getComputedTiming().endTime !== Infinity)
      await Promise.allSettled(fades.map((animation) => animation.finished))
    }, theme)
    const axe = new AxeBuilder({ page })
    const checked = theme === 'light' ? axe.withTags(wcag) : axe.withRules('color-contrast')
    for (const { id, impact, nodes } of (await checked.analyze()).violations)
      for (const node of nodes) problems.push(`${theme}: ${id} (${impact}) ${node.target.join(' ')}`)
  }
  return problems
}

/**
 * What the mouse can press and the keyboard cannot: an element with a click handler of Vue that is no control and has
 * none around it, and a control taken out of the Tab order. Vue keeps the handlers of an element under the symbol
 * `_vei`. The members of a widget that moves the focus with the arrows (a menu, tabs, a list of options) are fine, and so
 * are the elements of `besides`.
 */
export async function mouseOnly(page: Page, besides: readonly string[]): Promise<string[]> {
  const { handlers, problems } = await page.evaluate((exempt) => {
    const controls =
      'a[href], button, input, select, textarea, summary, [contenteditable="true"], [tabindex="0"]'
    const arrows = '[role="menu"], [role="tablist"], [role="listbox"]'
    const found = new Set<string>()
    let handlers = 0
    for (const element of document.querySelectorAll<HTMLElement>('body *')) {
      if (!element.checkVisibility({ visibilityProperty: true }) || element.closest('[inert]')) continue
      const key = Object.getOwnPropertySymbols(element).find((symbol) => symbol.description === '_vei')
      const invokers = key ? (element as unknown as Record<symbol, Record<string, unknown>>)[key]! : {}
      const clickable = Object.keys(invokers).some((name) => name.startsWith('onClick') && invokers[name])
      if (clickable) handlers++
      const control = element.matches(controls)
      if ((!clickable && !control) || element.closest(arrows)) continue
      if (
        control ? element.tabIndex >= 0 || element.isContentEditable : element.closest(`label, ${controls}`)
      )
        continue
      const name = element.dataset.testid ?? element.className
      if (!exempt.includes(name)) found.add(`<${element.localName}> ${name}`)
    }
    return { handlers, problems: [...found] }
  }, besides)
  // No handler at all means that Vue has renamed the symbol and the check sees nothing.
  expect(handlers, 'click handlers of Vue on the page').toBeGreaterThan(0)
  return problems
}

/**
 * Walks the page with Tab from its top to its end, as a person without a mouse does. A problem is a stop where nothing
 * shows the focus, a control Tab does not come to, and a place Tab does not leave. `caretOnly`: the fields whose focus is
 * shown by the caret alone.
 */
export async function tabWalk(page: Page, caretOnly: readonly string[]): Promise<string[]> {
  await page.evaluate((caret) => {
    const look = (element: Element) => {
      const { outlineStyle, outlineWidth, outlineColor, boxShadow, borderColor } = getComputedStyle(element)
      return [
        outlineStyle === 'none' ? '' : outlineStyle + outlineWidth + outlineColor,
        boxShadow,
        borderColor,
      ].join()
    }
    const nameOf = (element: HTMLElement) =>
      `<${element.localName}> ${element.dataset.testid ?? element.className}`
    // A field the page gave the focus to is compared with its look without it.
    if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
    const before = new Map(
      [...document.querySelectorAll('body *')].map((element) => [element, look(element)]),
    )
    const seen = new Set<Element>()
    const step = () => {
      const element = document.activeElement as HTMLElement | null
      if (!element || element === document.body || seen.has(element)) return null
      seen.add(element)
      // The ring is drawn by the element, by the box around it or by the label of a hidden input.
      const parts = [element, element.parentElement, element.nextElementSibling, element.closest('label')]
      const shown =
        element.localName === 'iframe' ||
        caret.some((selector) => element.matches(selector)) ||
        parts.some((part) => part && before.has(part) && before.get(part) !== look(part)) ||
        // Drawn after the walk began (the next page of a list).
        !before.has(element)
      return shown ? '' : `the focus is not seen on ${nameOf(element)}`
    }
    const missed = () =>
      [...before.keys()]
        .filter(
          (element): element is HTMLElement =>
            element instanceof HTMLElement &&
            element.isConnected &&
            element.matches('a[href], button, input, select, textarea, [tabindex="0"]') &&
            element.tabIndex >= 0 &&
            !element.matches(':disabled, [type="radio"]') &&
            !element.closest('[inert]') &&
            element.checkVisibility({ visibilityProperty: true }) &&
            !seen.has(element),
        )
        .map((element) => `Tab does not come to ${nameOf(element)}`)
    Object.assign(window, { tabStep: step, tabMissed: missed })
    // The walk begins at the top whatever was pressed before.
    document.body.tabIndex = -1
    document.body.focus()
    document.body.removeAttribute('tabindex')
  }, caretOnly)

  type Walk = { tabStep: () => string | null; tabMissed: () => string[] }
  const problems = new Set<string>()
  // Past the last stop the focus leaves the page or, in a dialog, comes back to the first one.
  for (let stops = 0; stops < 400; stops++) {
    await page.keyboard.press('Tab')
    const problem = await page.evaluate(() => (window as unknown as Walk).tabStep())
    if (problem === null) break
    if (problem) problems.add(problem)
  }
  for (const line of await page.evaluate(() => (window as unknown as Walk).tabMissed())) problems.add(line)
  return [...problems]
}

/** Presses Tab (or goes back with Shift+Tab) until the focus is on the element: the way there exists, and nothing on it keeps the focus. */
export async function tabTo(page: Page, target: Locator, key: 'Tab' | 'Shift+Tab' = 'Tab'): Promise<void> {
  await expect(target).toBeVisible()
  for (let presses = 0; presses < 150; presses++) {
    await page.keyboard.press(key)
    if (await target.evaluate((element) => element === document.activeElement)) return
  }
  throw new Error(`Tab does not come to ${target}`)
}
