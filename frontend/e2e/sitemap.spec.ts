import type { Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// Technical SEO (E17-02, spec.md §6, ADR-0208) in both profiles: robots.txt, the sitemap from its index to the pages, the
// RSS feeds of a blog and a topic, and one canonical address per page. Which posts and blogs the API lists is checked by
// the backend (PostSitemapApiTests, BlogSitemapApiTests).

const postAddress = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

/** A file that must be well-formed XML: the texts of the elements by a selector. */
async function xml(page: Page, path: string, type: string, selector: string): Promise<string[]> {
  const response = await page.request.get(path)
  expect(response.status(), path).toBe(200)
  expect(response.headers()['content-type'], path).toBe(`${type}; charset=utf-8`)
  expect(response.headers()['cache-control'], path).toMatch(/^public, max-age=\d+$/)
  const found = await page.evaluate(
    ([source, query]) => {
      const document = new DOMParser().parseFromString(source!, 'text/xml')
      if (document.querySelector('parsererror')) return null
      return [...document.querySelectorAll(query!)].map((element) => element.textContent ?? '')
    },
    [await response.text(), selector],
  )
  expect(found, path).not.toBeNull()
  return found!
}

/** The links of the head of the server's HTML. */
async function links(page: Page, path: string, headers: Record<string, string> = {}) {
  const html = await (await page.request.get(path, { headers })).text()
  return page.evaluate((source) => {
    const document = new DOMParser().parseFromString(source, 'text/html')
    const hrefs = (selector: string) =>
      [...document.querySelectorAll(selector)].map((link) => link.getAttribute('href'))
    return {
      canonical: hrefs('link[rel="canonical"]'),
      rss: hrefs('link[rel="alternate"][type="application/rss+xml"]'),
      ogUrl: document.querySelector('meta[property="og:url"]')?.getAttribute('content') ?? null,
    }
  }, html)
}

test.describe('sitemap, RSS и канонические адреса', () => {
  test('robots.txt ведёт к sitemap, sitemap — к страницам по их каноническим адресам', async ({
    page,
    baseURL,
  }) => {
    const robots = await (await page.request.get('/robots.txt')).text()
    const index = robots.match(/^Sitemap: (.+)$/m)?.[1]
    expect(index).toBe(`${baseURL}/sitemap.xml`)

    const parts = await xml(page, index!, 'application/xml', 'sitemap > loc')
    expect(parts).toEqual([
      `${baseURL}/sitemap/pages.xml`,
      `${baseURL}/sitemap/blogs-1.xml`,
      `${baseURL}/sitemap/posts-2026-11-1.xml`,
      `${baseURL}/sitemap/posts-2026-11-2.xml`,
    ])
    const pages: string[] = []
    for (const part of parts) pages.push(...(await xml(page, part, 'application/xml', 'url > loc')))
    expect(new Set(pages).size).toBe(pages.length)
    for (const path of ['/', '/new', '/u/anna', '/books', postAddress])
      expect(pages).toContain(`${baseURL}${path}`)

    // Every address answers itself, without a redirect, and is the canonical one of its page.
    for (const address of [
      `${baseURL}/`,
      `${baseURL}/u/anna`,
      `${baseURL}/books`,
      `${baseURL}${postAddress}`,
    ]) {
      expect((await page.request.get(address, { maxRedirects: 0 })).status(), address).toBe(200)
      expect((await links(page, address)).canonical).toEqual([address])
    }

    // «Популярное» has an address of its own, but the home page shows the same (E08-05a, ADR-0222).
    expect(pages).not.toContain(`${baseURL}/popular`)
    expect((await links(page, '/popular')).canonical).toEqual([`${baseURL}/`])

    for (const missing of ['/sitemap/posts-2026-11-9.xml', '/sitemap/blogs-9.xml', '/sitemap/other.xml'])
      expect((await page.request.get(missing)).status(), missing).toBe(404)
  })

  test('у блога и темы есть RSS, страница его называет', async ({ page, baseURL }) => {
    for (const [path, title, post] of [
      ['/u/anna', 'Анна', postAddress],
      ['/books', 'Книги', '/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni'],
    ]) {
      const { rss } = await links(page, path!)
      expect(rss).toEqual([`${baseURL}${path}/rss.xml`])
      expect(await xml(page, rss[0]!, 'application/rss+xml', 'channel > title')).toEqual([title])
      expect(await xml(page, rss[0]!, 'application/rss+xml', 'item > link')).toContain(`${baseURL}${post}`)
    }
    expect(await xml(page, '/science/rss.xml', 'application/rss+xml', 'item')).toEqual([])

    // One address per feed; no feed of what is not there, an error to retry when the API fails.
    const moved = await page.request.get('/anna/rss.xml', { maxRedirects: 0 })
    expect([moved.status(), moved.headers().location]).toEqual([301, '/u/anna/rss.xml'])
    for (const missing of ['/u/nobody/rss.xml', '/settings/rss.xml'])
      expect((await page.request.get(missing)).status(), missing).toBe(404)
    expect((await page.request.get('/outage/rss.xml')).status()).toBe(503)
  })

  test('канонический адрес у страницы один', async ({ page, baseURL }) => {
    // However the page is reached: a query, a slash at the end, another host of the same site.
    for (const path of [postAddress, `${postAddress}?from=feed`]) {
      const { canonical, ogUrl } = await links(page, path, { host: 'www.other.test' })
      expect(canonical).toEqual([`${baseURL}${postAddress}`])
      expect(ogUrl).toBe(canonical[0])
    }
    expect((await links(page, '/books/?from=feed')).canonical).toEqual([`${baseURL}/books`])
    // An old slug leads to the address with 301.
    const old = await page.request.get(postAddress.replace('privet-mir', 'staroe'), { maxRedirects: 0 })
    expect([old.status(), old.headers().location]).toEqual([301, postAddress])
    // A closed page has none, and the link follows a move in the browser.
    expect((await links(page, '/menu')).canonical).toEqual([])
    await page.goto('/menu')
    await waitForHydration(page)
    const canonical = page.locator('link[rel="canonical"]')
    await expect(canonical).toHaveCount(0)
    await press(page.getByTestId('menu-screen').locator('a[href="/topics"]'))
    await page.waitForURL('/topics')
    await expect(canonical).toHaveAttribute('href', `${baseURL}/topics`)
  })

  test('у скрытого блога нет RSS ни для кого', async ({ page }) => {
    const octet = () => Math.floor(Math.random() * 254) + 1
    const client = `10.${octet()}.${octet()}.${octet()}`
    await page.context().setExtraHTTPHeaders({ 'x-forwarded-for': client })
    await page.goto(isTouch() ? '/menu' : '/')
    await press(
      page.getByTestId(isTouch() ? 'menu-screen' : 'shell-header').getByRole('link', { name: 'Войти' }),
    )
    await page.waitForURL((url) => url.pathname === '/')
    expect((await page.request.get('/u/anna/rss.xml')).status()).toBe(200)

    await page.goto('/settings/privacy')
    await waitForHydration(page)
    await press(page.getByRole('checkbox', { name: 'Скрыть профиль' }))
    // Its owner, signed in, gets no more than a guest.
    await expect.poll(async () => (await page.request.get('/u/anna/rss.xml')).status()).toBe(404)
    expect(await (await page.request.get('/u/anna/rss.xml')).text()).not.toContain('Привет, мир')
    expect((await links(page, '/u/anna')).rss).toEqual([])
  })
})
