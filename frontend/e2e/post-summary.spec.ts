import type { Page } from '@playwright/test'
import { axeProblems } from './accessibility'
import {
  endSession,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  press,
  test,
  waitForHydration,
} from './fixtures'

// The automatic summary of a long post (E17-11, ADR-0271) in both profiles against the fake API (e2e/fake-api.mjs):
// a reader sees «Краткое содержание» above the text with the mark «Краткое содержание создано автоматически»; a short
// post shows nothing; the read shows a hidden status while it waits and a failure with «Повторить». The author hides the
// summary — readers stop seeing it at once — and shows it again. The rules are tested by the backend
// (PostSummaryApiTests, PostSummaryWorkersTests), the block's states in tests/post/post-summary.spec.ts.

const summaryPostId = '0195f3a0-0000-7000-8000-0000000000ea'
const summaryPost = `/u/anna/${summaryPostId}`
const shortPost = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'

async function signIn(page: Page): Promise<void> {
  await page.goto(isTouch() ? '/menu' : '/')
  const login = isTouch()
    ? page.getByTestId('menu-screen').getByRole('link', { name: 'Войти' })
    : page.getByTestId('shell-header').getByRole('link', { name: 'Войти' })
  await press(login)
  await page.waitForURL((url) => url.pathname === '/')
}

/** A client address of its own: the fake keeps the author's switch per address, so the profiles do not race. */
async function ownAddress(page: Page): Promise<void> {
  const octet = () => Math.floor(Math.random() * 254) + 1
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` })
}

test.use({ actionTimeout: 10_000 })

test.describe('краткое содержание поста', () => {
  test('читатель видит краткое содержание с пометкой, у короткого поста его нет', async ({ page }) => {
    await page.goto(summaryPost)
    await waitForHydration(page)

    const summary = page.getByTestId('post-summary')
    await expect(summary.getByRole('heading', { level: 2, name: 'Краткое содержание' })).toBeVisible()
    await expect(page.getByTestId('post-summary-text')).toContainText('собрал теплицу')
    await expect(page.getByTestId('post-summary-mark')).toHaveText('Краткое содержание создано автоматически')
    await expect(page.getByTestId('post-summary-switch')).toHaveCount(0)
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await page.goto(shortPost)
    await waitForHydration(page)
    await expect(page.getByTestId('post-header')).toBeVisible()
    await expect(page.getByTestId('post-summary-loading')).toHaveCount(0)
    await expect(page.getByTestId('post-summary')).toHaveCount(0)
    await expect(page.getByTestId('post-summary-error')).toHaveCount(0)
  })

  test('автор скрывает краткое содержание — читатели сразу его не видят — и показывает снова', async ({
    page,
  }) => {
    await ownAddress(page)
    await signIn(page)
    await page.goto(summaryPost)
    await waitForHydration(page)

    const toggle = page.getByTestId('post-summary-switch')
    await expect(toggle).toHaveText('Скрыть краткое содержание')
    await press(toggle)
    await expect(page.getByTestId('post-summary-off')).toContainText('читатели его не видят')
    await expect(page.getByTestId('post-summary-text')).toHaveCount(0)
    await expect(toggle).toHaveText('Показать краткое содержание')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    // A reader of the same address: hidden at once.
    await endSession(page)
    await page.goto(summaryPost)
    await waitForHydration(page)
    await expect(page.getByTestId('post-summary-loading')).toHaveCount(0)
    await expect(page.getByTestId('post-summary')).toHaveCount(0)

    await signIn(page)
    await page.goto(summaryPost)
    await waitForHydration(page)
    await press(page.getByTestId('post-summary-switch'))
    await expect(page.getByTestId('post-summary-text')).toContainText('собрал теплицу')
  })
})

test.describe('краткое содержание: загрузка и сбой', () => {
  // The failure below is the site's 502, which the browser logs as a failed load.
  test.use({ missingResources: [`post-summary?id=${summaryPostId}`] })

  test('пока читается — скрытый статус, при сбое — «Повторить»', async ({ page }) => {
    let release: () => void = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/bff/post-summary?*', async (route) => {
      await held
      await route.fulfill({ status: 502, body: '' })
    })
    await page.goto(summaryPost)
    await waitForHydration(page)

    const loading = page.getByTestId('post-summary-loading')
    await expect(loading).toHaveAttribute('aria-busy', 'true')
    await expect(loading.getByRole('status')).toHaveText('Загружаем краткое содержание')
    release()

    const error = page.getByTestId('post-summary-error')
    await expect(error).toContainText('Не удалось загрузить краткое содержание')
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])

    await page.unroute('**/bff/post-summary?*')
    await press(error.getByRole('button', { name: 'Повторить' }))
    await expect(page.getByTestId('post-summary-text')).toContainText('собрал теплицу')
  })
})
