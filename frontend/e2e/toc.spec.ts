import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The table of contents and the reading time of a long read (E07-15, ADR-0154) in both profiles against the fake API
// (e2e/fake-api.mjs): «Большой разбор» has three H2 and one H3. On the desktop (1440 px) the table stands in the
// shell's right column; on a phone (390 px) «Оглавление» of the action panel opens it in a sheet. A link scrolls to its
// heading and the section is then marked current. The feed card of «Привет, мир» shows its reading time.
const address = '/u/anna/0195f3a0-0000-7000-8000-0000000000e9'

const toc = (page: Page) => page.getByRole('navigation', { name: 'Оглавление' })

async function headingInSight(page: Page, name: string): Promise<boolean> {
  const rect = await page.getByRole('heading', { name, exact: true }).boundingBox()
  const height = await page.evaluate(() => window.innerHeight)
  return rect !== null && rect.y >= 0 && rect.y < height / 2
}

test.describe('оглавление лонгрида', () => {
  test('время чтения в шапке поста и в карточке ленты', async ({ page }) => {
    await page.goto(address)
    await waitForHydration(page)
    await expect(page.getByTestId('post-header').getByTestId('post-reading-time')).toHaveText(
      'Время чтения: 6 мин',
    )

    await page.goto('/new')
    await waitForHydration(page)
    const long = page.getByTestId('feed-item').filter({ hasText: 'Привет, мир' })
    await expect(long.getByTestId('feed-card-reading-time')).toHaveText('Время чтения: 4 мин')
    const short = page.getByTestId('feed-item').filter({ hasText: 'Книги осени' })
    await expect(short.getByTestId('feed-card-reading-time')).toHaveCount(0)
  })

  test('строится из H2/H3, ведёт к разделу и отмечает текущий', async ({ page }) => {
    await page.goto(address)
    await waitForHydration(page)

    if (isTouch()) {
      // A phone: no right column; the panel's «Оглавление» opens the table in a sheet.
      await expect(page.getByTestId('shell-aside')).toBeHidden()
      await press(page.getByTestId('post-toc-open'))
      const sheet = page.getByRole('dialog', { name: 'Оглавление' })
      await expect(sheet).toBeVisible()
      await expect(sheet.getByTestId('post-toc-link')).toHaveText([
        'Введение',
        'Подробности',
        'Примеры',
        'Итоги',
      ])
      await expectNoHorizontalScroll(page)
      await press(sheet.getByRole('link', { name: 'Примеры' }))
      await expect(sheet).toBeHidden()
    } else {
      // The desktop: the table at the top of the right column, no button in the panel.
      await expect(page.getByTestId('post-toc-open')).toBeHidden()
      await expect(toc(page).getByTestId('post-toc-link')).toHaveText([
        'Введение',
        'Подробности',
        'Примеры',
        'Итоги',
      ])
      await press(toc(page).getByRole('link', { name: 'Примеры' }))
      await expect(toc(page).getByRole('link', { name: 'Примеры' })).toHaveAttribute(
        'aria-current',
        'location',
      )
    }

    await expect.poll(() => headingInSight(page, 'Примеры')).toBe(true)
    await expect(page.getByRole('heading', { name: 'Примеры', exact: true })).toBeFocused()
    await expect(page).toHaveURL(/#h-lh2$/)

    if (isTouch()) await press(page.getByTestId('post-toc-open'))
    const current = toc(page).locator('[aria-current="location"]')
    await expect(current).toHaveText('Примеры')
  })
})
