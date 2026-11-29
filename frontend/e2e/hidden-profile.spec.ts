import type { Browser, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The hidden profile (E04-10, FR-PROFILE, ADR-0128) in both profiles against the fake API (e2e/fake-api.mjs, which keeps
// the privacy per client address): the owner hides the blog in «Приватность и блокировки», «Показывать посты всем»
// opens only then; a guest of the same address then sees only the name, the nickname and the avatar with «Войти», and
// the page asks search engines not to index it. That the posts stay in the feeds with «Показывать посты всем» and leave
// them without it, and that the lists and tabs refuse guests, is tested by the backend (HiddenProfileFeedApiTests,
// HiddenProfileApiTests).

async function asOwnClient(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const client = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client })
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

// A guest with the same client address and the same screen size.
async function guest(browser: Browser, client: string): Promise<Page> {
  const context = await browser.newContext({
    viewport: isTouch() ? { width: 390, height: 844 } : { width: 1440, height: 900 },
    extraHTTPHeaders: { 'x-forwarded-for': client },
  })
  return context.newPage()
}

const robots = (page: Page) => page.locator('meta[name="robots"]')

test.use({ actionTimeout: 10_000 })

test.describe('скрытый профиль', () => {
  test('владелец скрывает профиль, гость видит только имя и «Войти», поисковикам — noindex', async ({
    page,
    browser,
  }) => {
    const client = await asOwnClient(page)
    await signIn(page)
    await page.goto('/settings/privacy')
    await waitForHydration(page)

    const section = page.getByTestId('profile-privacy')
    const hidden = section.getByRole('checkbox', { name: 'Скрыть профиль' })
    const showAll = section.getByRole('checkbox', { name: 'Показывать посты всем' })
    await expect(hidden).not.toBeChecked()
    await expect(showAll).toBeChecked()
    await expect(showAll).toBeDisabled()
    await expectNoHorizontalScroll(page)

    await press(hidden)
    await expect(page.getByText('Изменения сохранены')).toBeVisible()
    await expect(hidden).toBeChecked()
    await expect(showAll).toBeEnabled()

    // The owner still sees the whole blog, which asks not to be indexed.
    await page.goto('/u/anna')
    await waitForHydration(page)
    await expect(page.getByTestId('blog')).toContainText('Пишу о книгах и городах.')
    await expect(robots(page)).toHaveAttribute('content', 'noindex')

    const visitor = await guest(browser, client)
    await visitor.goto('/u/anna')
    const card = visitor.getByTestId('blog-hidden')
    await expect(card.getByRole('heading', { level: 1 })).toHaveText('Анна')
    await expect(card).toContainText('@anna')
    await expect(card).toContainText('Профиль скрыт')
    await expect(card).not.toContainText('Пишу о книгах и городах.')
    await expect(card.getByRole('link', { name: 'Войти, чтобы посмотреть' })).toHaveAttribute(
      'href',
      '/auth/sign-in?returnTo=%2Fu%2Fanna',
    )
    await expect(visitor.getByTestId('blog')).toHaveCount(0)
    await expect(robots(visitor)).toHaveAttribute('content', 'noindex')
    await expectNoHorizontalScroll(visitor)
    await visitor.context().close()
  })

  test('открытый профиль гость видит целиком, без noindex', async ({ page }) => {
    await asOwnClient(page)
    await page.goto('/u/anna')
    await waitForHydration(page)
    await expect(page.getByTestId('blog')).toContainText('Пишу о книгах и городах.')
    await expect(robots(page)).toHaveCount(0)
  })
})
