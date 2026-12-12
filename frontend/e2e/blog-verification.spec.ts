import { expect, expectNoHorizontalScroll, test, waitForHydration } from './fixtures'

// The mark of authenticity beside a blog's name (E16-09, ADR-0259) in both profiles against the fake API: the
// administration verified Boris, so the mark stands beside his name on his blog's page, on the card of his post in a
// feed and on the post's page; Anna has none. Who puts and takes the mark is tested by the backend
// (AdminBlogVerificationApiTests) and the admin panel (admin/e2e/users.spec.ts).
const bookPost = '0195f3a0-0000-7000-8000-0000000000c3'

test.describe('отметка подлинности блога', () => {
  test('стоит у имени в шапке блога и только у отмеченного', async ({ page }) => {
    await page.goto('/u/boris')
    await waitForHydration(page)
    const mark = page.getByTestId('verified-mark')
    await expect(mark).toBeVisible()
    await expect(mark).toHaveAccessibleName('Подлинность подтверждена администрацией')
    await expect(page.getByRole('heading', { level: 1, name: 'Борис' })).toBeVisible()
    await expectNoHorizontalScroll(page)

    await page.goto('/u/anna')
    await waitForHydration(page)
    await expect(page.getByRole('heading', { level: 1, name: 'Анна' })).toBeVisible()
    await expect(page.getByTestId('verified-mark')).toHaveCount(0)
  })

  test('стоит у имени автора в карточке ленты и на странице поста', async ({ page }) => {
    await page.goto('/new')
    await waitForHydration(page)
    const author = page.getByTestId('feed-card-author')
    await expect(author.filter({ hasText: 'Борис' }).getByTestId('verified-mark')).toBeVisible()
    await expect(author.filter({ hasText: 'Анна' }).getByTestId('verified-mark')).toHaveCount(0)

    await page.goto(`/books/${bookPost}-knigi-oseni`)
    await waitForHydration(page)
    await expect(page.getByTestId('post-author').getByTestId('verified-mark')).toBeVisible()
    await expectNoHorizontalScroll(page)
  })
})
