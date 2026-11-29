import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Footnotes and the list of sources (E05-27, ADR-0152) in both profiles against the fake API (e2e/fake-api.mjs): the
// author puts a footnote from the floating panel, it is numbered by itself — a footnote put earlier in the text takes
// number 1 — and the published post jumps from a marker to its footnote and back; the sources with an address are in
// the page's schema.org Article as `citation`, in the server's HTML with the page's nonce. The document's rules are
// FootnoteBlockTests'; the markup of the page is tests/post/footnotes.spec.ts'.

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

const paragraphs = (page: Page) => page.locator('.ce-paragraph')
const footnoteTool = (page: Page) => page.locator('.ce-inline-toolbar [data-item-name="footnote"]')

/** Selects the last `count` characters before the caret with the keyboard and puts a footnote there from the panel. */
async function footnoteAt(page: Page, count: number) {
  for (let i = 0; i < count; i++) await page.keyboard.press('Shift+ArrowLeft')
  await expect(footnoteTool(page)).toBeVisible()
  await press(footnoteTool(page))
}

/** Where an element is against the window: wholly in sight or not. */
async function inSight(page: Page, selector: string): Promise<boolean> {
  return page.evaluate((query) => {
    const element = document.querySelector(query)
    if (!element) return false
    const rect = element.getBoundingClientRect()
    return rect.top >= 0 && rect.bottom <= window.innerHeight
  }, selector)
}

test.describe('сноски и источники', () => {
  test('сноска ставится из панели, нумеруется сама, к ней и обратно можно перейти', async ({ page }) => {
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    await press(paragraphs(page).first())
    await page.keyboard.type('Вступление')
    await page.keyboard.press('Enter')
    await page.keyboard.type('Земля вращается')
    await footnoteAt(page, 9)
    const list = page.getByTestId('editor-footnotes')
    await expect(list.getByTestId('editor-footnote')).toHaveCount(1)
    // The caret is in the footnote's text: the author writes it at once.
    const firstText = list.locator('.ce-footnotes__text').first()
    await expect(firstText).toBeFocused()
    await page.keyboard.type('Коперник, «О вращении небесных сфер»')
    await list.locator('.ce-footnotes__url').first().fill('example.test/copernicus')

    // A footnote put earlier in the text takes number 1; the first becomes 2.
    await press(paragraphs(page).first())
    await page.keyboard.press('End')
    await footnoteAt(page, 4)
    await expect(list.getByTestId('editor-footnote')).toHaveCount(2)
    // The new footnote comes first in the text, so its entry is first in the list; the caret is in its text.
    await expect(list.locator('.ce-footnotes__text').first()).toBeFocused()
    await page.keyboard.type('Пояснение без ссылки')
    await expect(list.locator('.ce-footnotes__number')).toHaveText(['1', '2'])
    await expect(list.locator('.ce-footnotes__text')).toHaveText([
      'Пояснение без ссылки',
      'Коперник, «О вращении небесных сфер»',
    ])
    // The markers in the text, in reading order, are those of the entries in the list's order.
    const markerIds = await paragraphs(page).evaluateAll((elements) =>
      elements.flatMap((element) =>
        Array.from(element.querySelectorAll('sup[data-footnote]'), (sup) =>
          sup.getAttribute('data-footnote'),
        ),
      ),
    )
    const entryIds = await list
      .getByTestId('editor-footnote')
      .evaluateAll((items) => items.map((item) => (item as HTMLElement).dataset.id))
    expect(markerIds).toHaveLength(2)
    expect(markerIds).toEqual(entryIds)

    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}$/)
    const post = page.getByTestId('post')
    const markers = post.locator('sup.footnote-ref a[role="doc-noteref"]')
    await expect(markers).toHaveText(['1', '2'])
    const sources = post.getByTestId('post-footnotes')
    await expect(sources.getByRole('heading', { name: 'Источники' })).toBeVisible()
    await expect(sources.getByTestId('post-footnote')).toHaveText([
      /1\.\s*Пояснение без ссылки/,
      /2\.\s*Коперник, «О вращении небесных сфер»\s*https:\/\/example\.test\/copernicus/,
    ])
    await expect(sources.getByTestId('post-footnote-source')).toHaveAttribute(
      'rel',
      'noopener noreferrer nofollow ugc',
    )

    // To the footnote and back.
    await page.evaluate(() => window.scrollTo(0, 0))
    await press(markers.nth(1))
    await expect(page).toHaveURL(/#fn-2$/)
    await expect.poll(() => inSight(page, '#fn-2')).toBe(true)
    await press(sources.getByTestId('post-footnote-back').nth(1))
    await expect(page).toHaveURL(/#fnref-2$/)
    await expect.poll(() => inSight(page, '#fnref-2')).toBe(true)

    // The sources with an address are the Article's citation (schema.org), in the server's HTML with the nonce.
    const html = await (await page.request.get(new URL(page.url()).pathname)).text()
    const script = /<script nonce="[^"]+"[^>]*type="application\/ld\+json"[^>]*>([^<]*)<\/script>/.exec(html)
    expect(script).not.toBeNull()
    const article = JSON.parse(script![1]!) as Record<string, unknown>
    expect(article).toMatchObject({
      '@context': 'https://schema.org',
      '@type': 'Article',
      citation: [
        {
          '@type': 'CreativeWork',
          name: 'Коперник, «О вращении небесных сфер»',
          url: 'https://example.test/copernicus',
        },
      ],
    })
  })
})
