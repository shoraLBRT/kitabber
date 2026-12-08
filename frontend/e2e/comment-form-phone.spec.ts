import type { Locator, Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import {
  box,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  keyboard,
  press,
  test,
  waitForHydration,
} from './fixtures'

// The comment form pinned to the bottom of a phone above the keyboard (E09-16, #369, ADR-0226): under the post and as a
// reply, up to 639 px. Chromium opens no on-screen keyboard here: `keyboard` makes the visual viewport as short as a
// phone's keyboard does. The form in the page at other widths is in e2e/comment-form.spec.ts.

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const short = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'
/** What a keyboard leaves of the 844 px of the profile's window. */
const visible = 508

test.skip(() => !isTouch(), 'the form is pinned on a phone only')

async function openPost(page: Page, path = titled): Promise<Locator> {
  await page.goto('/menu')
  await press(page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' }))
  await page.waitForURL((url) => url.pathname === '/')
  await page.goto(path)
  await waitForHydration(page)
  const comments = page.getByTestId('comments')
  await expect(comments.getByTestId('comment-form')).toBeVisible()
  return comments
}

const panel = (page: Page) => page.getByTestId('comment-form-panel')
const tabBar = (page: Page) => page.getByTestId('tab-bar')
const scrollY = (page: Page) => page.evaluate(() => Math.round(window.scrollY))

/** The form ends where the visible part of the window does. */
async function expectBottom(page: Page, bottom: number) {
  await expect
    .poll(async () => {
      const rect = await box(panel(page))
      return Math.round(rect.y + rect.height)
    })
    .toBe(bottom)
}

const comment = (comments: Locator, text: string) =>
  comments.getByTestId('comment').filter({ hasText: text }).last()

test('форма под постом прижата к низу и поднимается над клавиатурой, панели вкладок нет', async ({
  page,
}) => {
  const comments = await openPost(page)
  const folded = comments.getByTestId('comment-form-open')
  await folded.scrollIntoViewIfNeeded()
  await expect(tabBar(page)).toBeVisible()
  const before = { scroll: await scrollY(page), tree: (await box(comments.getByTestId('comment-tree'))).y }

  await press(folded)
  const field = comments.getByRole('textbox', { name: 'Текст комментария' })
  await expect(field).toBeFocused()
  await expect(page.getByTestId('comment-form-title')).toHaveText('Новый комментарий')
  await expectBottom(page, 844)
  await expect(tabBar(page)).toHaveCount(0)
  await keyboard(page, visible)
  await expectBottom(page, visible)
  expect(await scrollY(page)).toBe(before.scroll)
  expect((await box(comments.getByTestId('comment-tree'))).y).toBeCloseTo(before.tree, 0)
  await expectNoHorizontalScroll(page)

  // The last comment comes out from under the form and the keyboard.
  const last = comments.getByTestId('comment').last()
  await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight))
  await expect
    .poll(async () => {
      const rect = await box(last)
      return rect.y + rect.height <= (await box(panel(page))).y
    })
    .toBe(true)

  await keyboard(page, null)
  await expectBottom(page, 844)
  await press(page.getByRole('button', { name: 'Закрыть форму' }))
  await expect(panel(page)).toHaveCount(0)
  await expect(folded).toBeFocused()
  await expect(tabBar(page)).toBeVisible()
  await expect(page.getByTestId('bottom-form-room')).toHaveCount(0)
})

test('ответ говорит, кому он, и не закрывает комментарий, на который отвечают', async ({ page }) => {
  const comments = await openPost(page)
  const answered = comment(comments, 'Вторая ветка')
  const reply = answered.getByTestId('comment-reply').first()
  // The comment stands at the very bottom of what is seen, where the form comes.
  await reply.evaluate((element) => {
    const { bottom } = element.getBoundingClientRect()
    window.scrollBy(0, bottom - (window.innerHeight - 90))
  })
  await press(reply)
  const field = answered.getByRole('textbox', { name: 'Текст ответа' })
  await expect(field).toBeFocused()
  await expect(page.getByTestId('comment-form-title')).toHaveText(
    `Ответ: ${await answered.getByTestId('comment-author').first().textContent()}`,
  )
  await keyboard(page, visible)
  await expectBottom(page, visible)
  const inSight = async () => {
    const text = await box(answered.getByTestId('comment-text').first())
    const action = await box(reply)
    return text.y >= 0 && action.y + action.height <= (await box(panel(page))).y
  }
  await expect.poll(inSight).toBe(true)
  expect(await axeProblems(page)).toEqual([])

  // Closing leaves the page where it is and gives the focus back.
  const at = await scrollY(page)
  await page.keyboard.press('Escape')
  await expect(field).toHaveCount(0)
  await expect(reply).toBeFocused()
  await expect(tabBar(page)).toBeVisible()
  expect(await scrollY(page)).toBe(at)

  await press(reply)
  await field.fill('Ответ у клавиатуры')
  await press(answered.getByTestId('comment-form-send'))
  await expect(panel(page)).toHaveCount(0)
  await expect(tabBar(page)).toBeVisible()
  await expect(comment(comments, 'Ответ у клавиатуры')).not.toHaveAttribute('aria-busy', 'true')
})

test('другой ответ занимает место прежнего, текст ждёт в черновике и переживает поворот', async ({
  page,
}) => {
  const comments = await openPost(page)
  const first = comments.getByTestId('comment-reply').first()
  const second = comments.getByTestId('comment-reply').nth(1)
  await press(first)
  await page.getByTestId('comment-form-text').fill('Начатый ответ')
  await press(second)
  await expect(page.getByTestId('comment-form-text')).toHaveCount(1)
  await expect(page.getByTestId('comment-form-text')).toHaveValue('')
  await press(first)
  const field = page.getByTestId('comment-form-text')
  await expect(field).toHaveCount(1)
  await expect(field).toHaveValue('Начатый ответ')

  // From 640 px up the form is in the page, as before, with the same field in the focus.
  await page.setViewportSize({ width: 844, height: 390 })
  await expect(page.locator('[data-pinned]')).toHaveCount(0)
  await expect(field).toHaveValue('Начатый ответ')
  await expect(field).toBeFocused()
  await expect(field).toBeInViewport()
  await expect(tabBar(page)).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 })
  await expectBottom(page, 844)
  await expect(field).toBeFocused()
  await expect(tabBar(page)).toHaveCount(0)
})

test('длинный текст, упоминания и ширина 320 px умещаются над клавиатурой', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 })
  const comments = await openPost(page)
  await press(comments.getByTestId('comment-form-open'))
  await keyboard(page, 300)
  await expectBottom(page, 300)
  const field = comments.getByTestId('comment-form-text')
  await field.fill('Строка\n'.repeat(60))
  await expectBottom(page, 300)
  expect((await box(field)).height).toBeLessThanOrEqual(132)
  expect((await box(panel(page))).y).toBeGreaterThanOrEqual(0)
  await expectNoHorizontalScroll(page)

  await field.fill('')
  const at = await scrollY(page)
  await field.pressSequentially('@а')
  const list = comments.getByTestId('comment-mentions')
  await expect(list).toHaveAttribute('data-state', 'found')
  const rect = await box(list)
  expect(rect.y).toBeGreaterThanOrEqual(0)
  expect(rect.y + rect.height).toBeLessThanOrEqual((await box(field)).y + 1)
  expect(await scrollY(page)).toBe(at)
  // Escape closes the list first, then the form.
  await page.keyboard.press('Escape')
  await expect(list).toHaveCount(0)
  await expect(field).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(field).toHaveCount(0)
})

test('раскрытая страницей форма не закрывает пост: к низу её прижимает нажатие на поле', async ({ page }) => {
  const comments = await openPost(page, short)
  const field = comments.getByTestId('comment-form-text')
  await expect(field).toBeVisible()
  await expect(page.locator('[data-pinned]')).toHaveCount(0)
  await expect(tabBar(page)).toBeVisible()
  await press(field)
  await expectBottom(page, 844)
  await expect(field).toBeFocused()
  await expect(tabBar(page)).toHaveCount(0)

  // Leaving the page takes everything back.
  await page.evaluate(() => window.scrollTo(0, 0))
  await press(page.getByTestId('shell-header').getByRole('link').first())
  await page.waitForURL((url) => url.pathname === '/')
  await expect(tabBar(page)).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.style.scrollPaddingBottom)).toBe('')
})

test('сбой отправки возвращает форму к низу экрана с текстом и причиной', async ({ page }) => {
  const comments = await openPost(page)
  await press(comments.getByTestId('comment-form-open'))
  await comments.getByTestId('comment-form-text').fill('сбой')
  await press(comments.getByTestId('comment-form-send'))
  await expect(comments.getByTestId('comment-form-error')).toBeVisible()
  await expect(comments.getByTestId('comment-form-text')).toHaveValue('сбой')
  await expectBottom(page, 844)
})

test('фокус с клавиатуры не прячется под прижатой формой', async ({ page }) => {
  const comments = await openPost(page)
  await press(comments.getByTestId('comment-form-open'))
  await expectBottom(page, 844)
  for (let i = 0; i < 25; i++) {
    await page.keyboard.press('Tab')
    const covered = await page.evaluate(() => {
      const form = document.querySelector('[data-testid="comment-form-panel"]')!
      const active = document.activeElement!
      if (active === document.body || form.contains(active) || !active.closest('[data-testid="comments"]'))
        return null
      const rect = active.getBoundingClientRect()
      // The line that folds a branch is as tall as the branch: its beginning is enough.
      return rect.top >= form.getBoundingClientRect().top ? active.outerHTML.slice(0, 120) : null
    })
    expect(covered).toBeNull()
  }
})

test.describe('выбор о cookie ещё не сделан', () => {
  test.use({ cookieChoice: false })

  test('баннер уступает место форме и возвращается', async ({ page }) => {
    const comments = await openPost(page)
    const banner = page.getByTestId('cookie-banner')
    await expect(banner).toBeVisible()
    await comments
      .getByTestId('comment-form-open')
      .evaluate((element) => element.scrollIntoView({ block: 'center' }))
    await press(comments.getByTestId('comment-form-open'))
    await expectBottom(page, 844)
    await expect(banner).toHaveCount(0)
    await page.keyboard.press('Escape')
    await expect(banner).toBeVisible()
  })
})
