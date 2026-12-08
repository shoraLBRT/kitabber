import type { Browser, Page } from '@playwright/test'
import { expect, isTouch, press, test, waitForHydration } from './fixtures'

// What search engines and link previews read (E17-01, spec.md §6, ADR-0207) in both profiles, in the HTML the server
// renders: the markup of a post, a blog and a topic, noindex on the closed pages, and nothing of a hidden blog, a blocked
// post or a post taken off. The texts themselves are snapshots in tests/seo/seo.spec.ts.

/** The tags of the head of the server's HTML: the title, each meta by its name or property, and the JSON-LD. */
async function head(page: Page, path: string) {
  const html = await (await page.request.get(path)).text()
  return page.evaluate((source) => {
    const document = new DOMParser().parseFromString(source, 'text/html')
    const metas = [...document.querySelectorAll('meta[name], meta[property]')].map((meta) => [
      meta.getAttribute('name') ?? meta.getAttribute('property'),
      meta.getAttribute('content'),
    ])
    const script = document.querySelector('script[type="application/ld+json"]')
    return {
      title: document.title,
      meta: Object.fromEntries(metas) as Record<string, string | undefined>,
      jsonLd: script ? (JSON.parse(script.textContent!) as Record<string, unknown>) : null,
      robots: document.querySelectorAll('meta[name="robots"]').length,
      descriptions: document.querySelectorAll('meta[name="description"]').length,
    }
  }, html)
}

async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  // On the context: page.request sends it too.
  await page.context().setExtraHTTPHeaders({ 'x-forwarded-for': client })
  return client
}

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

async function guest(browser: Browser, client: string): Promise<Page> {
  const context = await browser.newContext({ extraHTTPHeaders: { 'x-forwarded-for': client } })
  return context.newPage()
}

const postAddress = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

test.describe('мета-теги и микроразметка', () => {
  test('пост: title, description, og:image и JSON-LD', async ({ page, baseURL }) => {
    const post = await head(page, postAddress)
    expect(post.title).toBe('Привет, мир')
    expect(post.robots).toBe(0)
    expect(post.descriptions).toBe(1)
    expect(post.meta.description).toContain('Первый абзац поста.')
    expect(post.meta).toMatchObject({
      'og:type': 'article',
      'og:title': 'Привет, мир',
      'og:description': post.meta.description,
      'og:url': `${baseURL}${postAddress}`,
      'og:image': `${baseURL}/share-image.png`,
      'og:image:width': '1200',
      'og:image:height': '630',
      'article:published_time': '2026-11-20T10:00:00Z',
      'article:author': `${baseURL}/u/anna`,
      'twitter:card': 'summary_large_image',
    })
    expect(post.meta['og:site_name']).toBeTruthy()
    expect(post.jsonLd).toMatchObject({
      '@type': 'Article',
      headline: 'Привет, мир',
      description: post.meta.description,
      image: `${baseURL}/share-image.png`,
      datePublished: '2026-11-20T10:00:00Z',
      author: { '@type': 'Person', name: 'Анна', url: `${baseURL}/u/anna` },
      publisher: { '@type': 'Organization' },
    })

    const image = await page.request.get('/share-image.png')
    expect(image.headers()['content-type']).toBe('image/png')
    expect((await image.body()).subarray(1, 4).toString('latin1')).toBe('PNG')
  })

  test('картинка поста без обложки — его первое фото', async ({ page }) => {
    const pictures = await head(page, '/u/anna/0195f3a0-0000-7000-8000-0000000000ca')
    expect(pictures.meta['og:image']).toMatch(/\/__images\/.+-og\.jpg$/)
    expect(pictures.jsonLd?.image).toBe(pictures.meta['og:image'])
  })

  test('блог и тема', async ({ page, baseURL }) => {
    await asOwnClient(page)
    const blog = await head(page, '/u/anna')
    expect(blog.title).toBe('Анна')
    expect(blog.meta).toMatchObject({
      description: 'Пишу о книгах и городах.',
      'og:type': 'profile',
      'og:title': 'Анна',
      'og:description': 'Пишу о книгах и городах.',
      'og:url': `${baseURL}/u/anna`,
      'og:image': `${baseURL}/share-image.png`,
    })
    const topic = await head(page, '/books')
    expect(topic.meta).toMatchObject({
      'og:type': 'website',
      'og:title': 'Книги',
      'og:url': `${baseURL}/books`,
    })
    expect(topic.meta.description).toBeTruthy()
    expect([blog.robots, topic.robots, blog.descriptions, topic.descriptions]).toEqual([0, 0, 1, 1])
  })

  test('закрытые страницы помечены noindex, открытые — нет', async ({ page }) => {
    for (const path of [
      '/login',
      '/register',
      '/menu',
      '/settings/cookies',
      '/rating?q=книги',
      '/rating/posts',
      '/ui',
    ])
      expect((await head(page, path)).meta.robots, path).toBe('noindex')
    const branch = `${postAddress}/comments/0195f3a0-0000-7000-8000-0000000000d1`
    expect((await head(page, branch)).meta.robots).toBe('noindex')
    for (const path of ['/', '/popular', '/new', '/rating', '/rating/topics', '/topics', '/rules'])
      expect((await head(page, path)).robots, path).toBe(0)

    await signIn(page)
    for (const path of [
      '/messages',
      '/notifications',
      '/bookmarks',
      '/drafts',
      '/write',
      '/settings/account',
      '/my',
    ])
      expect((await head(page, path)).meta.robots, path).toBe('noindex')

    // The mark follows a move in the browser.
    await page.goto('/menu')
    await waitForHydration(page)
    const robots = page.locator('meta[name="robots"]')
    await expect(robots).toHaveAttribute('content', 'noindex')
    await press(page.getByTestId('menu-screen').locator('a[href="/topics"]'))
    await page.waitForURL('/topics')
    await expect(robots).toHaveCount(0)
    await page.goBack()
    await expect(robots).toHaveAttribute('content', 'noindex')
  })

  test('скрытое не попадает в разметку', async ({ page, browser, baseURL }) => {
    const nothing = async (reader: Page, path: string, secrets: string[]) => {
      const found = await head(reader, path)
      expect(found.meta.robots, path).toBe('noindex')
      expect(found.jsonLd, path).toBeNull()
      expect(
        Object.keys(found.meta).filter((name) => /^(og:(?!site_name)|article:|twitter:)/.test(name)),
      ).toEqual([])
      for (const secret of secrets) expect(JSON.stringify(found)).not.toContain(secret)
    }

    // Blocked on a request of an authority (451) and not there at all (404).
    await nothing(page, '/u/anna/45145145-1451-4451-8451-451451451451', ['Роскомнадзор'])
    await nothing(page, '/u/anna/0195f3a0-0000-7000-8000-00000000dead', [])

    const client = await asOwnClient(page)
    await signIn(page)

    const reader = await guest(browser, client)
    await reader.goto(baseURL!)

    // A draft, for its author and for a guest (404); published, it has the markup; taken off (410), it has none again.
    const post = (path: string, data: unknown) =>
      page.request.post(path, { data, headers: { origin: baseURL! } })
    const body = { version: 1, blocks: [{ id: 'p', type: 'paragraph', data: { text: 'Тайный текст' } }] }
    const draft = await page.request.put('/bff/draft', {
      data: { title: 'Тайный заголовок', body },
      headers: { origin: baseURL! },
    })
    const { draftId: id } = (await draft.json()) as { draftId: string }
    await nothing(page, `/u/anna/${id}`, ['Тайный текст'])
    await nothing(reader, `/u/anna/${id}`, ['Тайный'])
    await post('/bff/publish', { draftId: id, title: 'Тайный заголовок', body })
    expect((await head(reader, `/u/anna/${id}`)).meta.description).toBe('Тайный текст')
    await post('/bff/post-unpublish', { id })
    await nothing(reader, `/u/anna/${id}`, ['Тайный'])

    // A hidden profile, for a guest and for its owner; its posts kept from guests (403).
    await page.goto('/settings/privacy')
    await waitForHydration(page)
    const showAll = page.getByRole('checkbox', { name: 'Показывать посты всем' })
    await press(page.getByRole('checkbox', { name: 'Скрыть профиль' }))
    await expect(showAll).toBeEnabled()
    await press(showAll)
    await expect(showAll).not.toBeChecked()
    await expect.poll(async () => (await reader.request.get(postAddress)).status()).toBe(403)
    await nothing(reader, '/u/anna', ['Пишу о книгах и городах.'])
    await nothing(page, '/u/anna', ['Пишу о книгах и городах.'])
    await nothing(reader, postAddress, ['Привет, мир', 'Первый абзац'])
    await reader.context().close()
  })
})
