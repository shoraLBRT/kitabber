import { randomUUID } from 'node:crypto'
import type { Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The GIF search of a comment (E06-11, ADR-0162) in both profiles against the fake API (e2e/fake-api.mjs, which
// answers as the API's fake provider): «GIF» opens the picker on the trending GIFs, a search finds others, the star
// keeps one among the favourites, and a picked GIF is attached as a picture and goes out in the comment. Every preview
// comes from the API's address: the page never contacts the provider (the fixture fails on a CSP violation). Without
// the provider's key the button is not there. The picker's states are in tests/comments/GifPicker.spec.ts; the
// server's rules in GifApiTests.

const api = 'http://127.0.0.1:3102'
const short = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'

// Each test its own client address: the fake keeps the favourites and the switch per address.
async function signIn(page: Page): Promise<string> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  const address = `10.${octet()}.${octet()}.${octet()}`
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': address, 'x-e2e-client': randomUUID() })
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
  return address
}

async function openForm(page: Page) {
  await page.goto(short)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  await expect(comments.getByRole('textbox', { name: 'Текст комментария' })).toBeVisible()
  return comments
}

test.describe('GIF в комментарии', () => {
  test('поиск, избранное и выбранная GIF уходит в комментарий', async ({ page }) => {
    await signIn(page)
    const comments = await openForm(page)

    await press(comments.getByTestId('comment-form-gif'))
    const picker = page.getByTestId('gif-picker')
    await expect(picker).toBeVisible()
    await expect(picker.getByTestId('gif-picker-item')).toHaveCount(12)
    const first = picker.getByTestId('gif-picker-pick').first().locator('img')
    await expect(first).toHaveAttribute('src', new RegExp(`^${api}/api/v1/gifs/preview\\?ref=`))
    await expect.poll(() => first.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBeGreaterThan(0)
    await expectNoHorizontalScroll(page)

    await picker.getByTestId('gif-picker-query').fill('кот')
    await expect(picker.getByTestId('gif-picker-item')).toHaveCount(10)
    await expect(picker.getByTestId('gif-picker-pick').first()).toHaveAccessibleName(/Кот/)

    const star = picker.getByTestId('gif-picker-star').first()
    await press(star)
    await expect(star).toHaveAttribute('aria-pressed', 'true')
    await press(picker.getByRole('tab', { name: 'Избранное' }))
    await expect(picker.getByTestId('gif-picker-favourite')).toHaveCount(1)

    await press(picker.getByTestId('gif-picker-favourite').getByTestId('gif-picker-pick'))
    await expect(picker).toBeHidden()
    const attachment = comments.getByTestId('comment-form-attachment')
    await expect(attachment).toHaveAttribute('data-state', 'ready')

    await press(comments.getByTestId('comment-form-send'))
    await expect(comments.getByTestId('comment-attachment-image')).toHaveCount(1)
  })

  test('без ключа поставщика кнопки «GIF» нет', async ({ page, request }) => {
    const address = await signIn(page)
    const off = await request.post(`${api}/__gifs-off`, { headers: { 'x-forwarded-for': address } })
    expect(off.status()).toBe(204)

    const comments = await openForm(page)

    await expect(comments.getByTestId('comment-form-photo')).toBeVisible()
    await expect(comments.getByTestId('comment-form-gif')).toHaveCount(0)
  })
})
