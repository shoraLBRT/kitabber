import { randomUUID } from 'node:crypto'
import type { Locator, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// The «Врезка», «Предупреждение» and «Спойлер» blocks (E05-17, ADR-0147) in both profiles against the fake API
// (e2e/fake-api.mjs): the author adds the three boxes from the block menu; on the published post the spoiler's text is
// neither in the page's text (what find-in-page searches) nor in the accessibility tree until the reader presses the
// button, and every box keeps readable contrast in the light and the dark theme. That the server cleans their text as
// a paragraph's is NoteBlockTests'.

async function signIn(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({
    'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}`,
    'x-e2e-client': randomUUID(),
  })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function addBox(page: Page, name: string, text: string) {
  // Enter at the end of a text or of a box goes on with an empty text block; the block menu turns it into the box.
  await page.keyboard.press('Enter')
  await expect(page.locator('.ce-paragraph:focus')).toHaveCount(1)
  await press(page.locator('.ce-toolbar__plus'))
  await press(page.locator('.ce-popover-item__title:visible').filter({ hasText: new RegExp(`^${name}$`) }))
  const field = page.locator('.ce-note__text').last()
  await expect(field).toBeFocused()
  await page.keyboard.type(text)
}

/** The WCAG 2.x contrast of two computed `rgb(…)` colours. */
function contrast(a: string, b: string): number {
  const luminance = (color: string) => {
    const [r, g, bl] = color
      .match(/\d+(\.\d+)?/g)!
      .slice(0, 3)
      .map((part) => {
        const c = Number(part) / 255
        return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
      })
    return 0.2126 * r! + 0.7152 * g! + 0.0722 * bl!
  }
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x)
  return (hi! + 0.05) / (lo! + 0.05)
}

async function colours(box: Locator, inner: string) {
  return box.evaluate((element, selector) => {
    const style = getComputedStyle(element)
    const target = element.querySelector(selector)!
    return {
      background: style.backgroundColor,
      text: getComputedStyle(target).color,
      icon: getComputedStyle(element.querySelector('svg')!).color,
      line: style.borderInlineStartColor,
    }
  }, inner)
}

// The subtle surface of brand/tokens in each theme: the boxes take the theme's colours, not fixed ones.
const surfaces = { light: 'rgb(238, 236, 230)', dark: 'rgb(38, 42, 47)' } as const

test.describe('блоки «Врезка», «Предупреждение», «Спойлер»', () => {
  test('спойлер раскрывается по нажатию и не находится поиском до раскрытия; блоки читаются в обеих темах', async ({
    page,
  }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Рассказ с разгадкой')
    await addBox(page, 'Врезка', 'Кстати, это важно')
    await addBox(page, 'Предупреждение', 'Осторожно, дальше разгадка')
    await addBox(page, 'Спойлер', 'Убийца — садовник')
    await expect(page.locator('.ce-note')).toHaveCount(3)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const callout = post.getByTestId('post-block-callout')
    const warning = post.getByTestId('post-block-warning')
    const spoiler = post.getByTestId('post-block-spoiler')
    await expect(callout).toContainText('Кстати, это важно')
    await expect(warning).toContainText('Осторожно, дальше разгадка')
    await expect(callout).toHaveAttribute('aria-label', 'Врезка')
    await expect(warning).toHaveAttribute('aria-label', 'Предупреждение')

    // Closed: the text is not in what the page shows, so find-in-page and screen readers have nothing to find.
    const toggle = spoiler.getByRole('button', { name: 'Показать спойлер' })
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(await page.evaluate(() => document.body.innerText)).not.toContain('садовник')
    expect(await post.ariaSnapshot()).not.toContain('садовник')

    await press(toggle)
    const hide = spoiler.getByRole('button', { name: 'Скрыть спойлер' })
    await expect(hide).toHaveAttribute('aria-expanded', 'true')
    await expect(spoiler.getByTestId('spoiler-text')).toHaveText('Убийца — садовник')
    expect(await page.evaluate(() => document.body.innerText)).toContain('Убийца — садовник')
    expect(await post.ariaSnapshot()).toContain('садовник')

    for (const theme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme: theme })
      for (const [box, inner] of [
        [callout, '.note__text'],
        [warning, '.note__text'],
        [spoiler, '.note__text'],
        [spoiler, '.note__toggle'],
      ] as const) {
        await expect.poll(async () => (await colours(box, inner)).background).toBe(surfaces[theme])
        const c = await colours(box, inner)
        expect(contrast(c.text, c.background), `${theme} ${inner} text`).toBeGreaterThanOrEqual(4.5)
        // Non-text contrast (WCAG 1.4.11) of the icon and the coloured line.
        expect(contrast(c.icon, c.background), `${theme} icon`).toBeGreaterThanOrEqual(3)
      }
      const line = (await colours(warning, '.note__text')).line
      expect(contrast(line, surfaces[theme]), `${theme} warning line`).toBeGreaterThanOrEqual(3)
    }

    // A second press hides the text again.
    await press(hide)
    await expect(toggle).toHaveAttribute('aria-expanded', 'false')
    expect(await page.evaluate(() => document.body.innerText)).not.toContain('садовник')
  })
})
