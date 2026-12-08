import type { Browser, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The author's choice for search engines (#586, spec.md §6, ADR-0228) in both profiles against the fake API: a post closed
// in the settings of publishing and a blog closed in its settings answer a guest with noindex in the HTML the server
// renders, while the page and the card of its link stay as they were. That the closed pages leave the sitemap is tested by
// the backend (PostSitemapApiTests, BlogSitemapApiTests).

// Its own client address: the fake API keeps the blog's choice per address, apart from the tests running alongside.
async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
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

/** What the server's HTML tells a search engine and a link preview. */
async function told(reader: Page, path: string) {
  const response = await reader.request.get(path)
  expect(response.status(), path).toBe(200)
  const html = await response.text()
  return {
    noindex: /<meta name="robots" content="noindex">/.test(html),
    card: /property="og:title" content="[^"]+"/.test(html),
    jsonLd: html.includes('application/ld+json'),
  }
}

const postAddress = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'

test.describe('выбор автора: скрыть от поисковиков', () => {
  test('автор закрывает пост в параметрах публикации и открывает его правкой', async ({ page, browser }) => {
    const client = await asOwnClient(page)
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')

    const choice = page.getByRole('checkbox', { name: 'Скрыть от поисковиков' })
    await expect(choice).not.toBeChecked()
    await press(choice)
    await expect(choice).toBeChecked()
    await expectNoHorizontalScroll(page)
    await page.getByTestId('editor-title').fill('Не для поисковиков')
    await press(page.locator('.ce-paragraph').first())
    await page.keyboard.type('Текст для читателей.')
    await press(page.getByTestId('editor-publish'))
    await page.waitForURL(/\/u\/anna\/[0-9a-f-]{36}/)
    await expect(page.getByTestId('post')).toContainText('Текст для читателей.')
    const path = new URL(page.url()).pathname
    const id = path.match(/[0-9a-f-]{36}/)![0]

    const reader = await guest(browser, client)
    expect(await told(reader, path)).toEqual({ noindex: true, card: true, jsonLd: true })
    expect(await told(reader, postAddress)).toEqual({ noindex: false, card: true, jsonLd: true })

    // The editor opens the published post with its choice; saved without it, the page is open again.
    await page.goto(`/write?post=${id}`)
    await waitForHydration(page)
    await expect(page.getByTestId('block-editor')).toHaveAttribute('data-state', 'ready')
    await expect(choice).toBeChecked()
    await choice.focus()
    await page.keyboard.press('Space')
    await expect(choice).not.toBeChecked()
    await press(page.getByTestId('editor-publish'))
    await page.waitForURL((url) => url.pathname.includes(id))
    expect(await told(reader, path)).toEqual({ noindex: false, card: true, jsonLd: true })
    await reader.context().close()
  })

  test('автор закрывает весь блог в настройках блога: страница и посты в нём', async ({ page, browser }) => {
    const client = await asOwnClient(page)
    await signIn(page)
    await page.goto('/settings/blog')
    await waitForHydration(page)
    const choice = page.getByRole('checkbox', { name: 'Скрыть блог от поисковиков' })
    await expect(choice).not.toBeChecked()
    await choice.focus()
    await page.keyboard.press('Space')
    await expect(page.getByText('Изменения сохранены')).toBeVisible()
    await expect(choice).toBeChecked()
    await expectNoHorizontalScroll(page)

    const reader = await guest(browser, client)
    for (const path of ['/u/anna', '/u/anna/comments', postAddress])
      expect(await told(reader, path), path).toMatchObject({ noindex: true, card: true })
    for (const path of ['/u/boris', '/books'])
      expect(await told(reader, path), path).toMatchObject({ noindex: false, card: true })
    // Nothing is kept from a reader.
    await reader.goto('/u/anna')
    await expect(reader.getByTestId('blog')).toContainText('Пишу о книгах и городах.')

    await page.reload()
    await waitForHydration(page)
    await expect(choice).toBeChecked()
    const saved = page.waitForResponse(
      (response) => response.url().endsWith('/bff/blog-indexing') && response.request().method() === 'PUT',
    )
    await press(choice)
    expect((await saved).ok()).toBe(true)
    expect(await told(reader, '/u/anna')).toMatchObject({ noindex: false })
    expect(await told(reader, postAddress)).toMatchObject({ noindex: false })
    await reader.context().close()
  })
})
