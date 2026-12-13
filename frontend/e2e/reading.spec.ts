import { randomUUID } from 'node:crypto'
import type { Locator, Page } from '@playwright/test'
import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The reading font and the text size of «Основные» (E02-09, #212, ADR-0230) in both profiles, against the fake API. The
// choice is kept in the account and drawn by the site's server, so the text has it from the first paint; it changes the
// text of posts everywhere and nothing of the interface. Every account here is its own (`x-fake-account` for the fake
// provider, `x-forwarded-for` for the fake API): the site's server remembers the choice per account.

const post = (end: string) => `/u/anna/0195f3a0-0000-7000-8000-0000000000${end}`
const titled = `${post('c1')}-privet-mir`

interface Person {
  'x-fake-account': string
  'x-forwarded-for': string
}

function newPerson(): Person {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { 'x-fake-account': randomUUID(), 'x-forwarded-for': `10.${octet()}.${octet()}.${octet()}` }
}

async function signIn(page: Page, person: Person = newPerson()): Promise<void> {
  await page.setExtraHTTPHeaders({ ...person })
  await page.goto('/auth/sign-in')
  await page.waitForURL((url) => url.pathname === '/')
}

async function openSettings(page: Page): Promise<void> {
  await page.goto('/settings/general')
  await waitForHydration(page)
  await expect(page.getByTestId('general-settings')).toBeVisible()
}

/** Picks an option of «Основные» and waits until the account has it. */
async function choose(page: Page, name: string): Promise<void> {
  const saved = page.waitForResponse((response) => response.url().endsWith('/bff/preferences/general'))
  await press(page.getByTestId('general-settings').getByText(name, { exact: true }))
  expect((await saved).status()).toBe(204)
  await expect(page.getByTestId('general-settings').getByRole('radio', { name, exact: true })).toBeChecked()
}

/** How the element's text is set: serif or not, its size and the height of its line in sizes. */
async function typeOf(element: Locator) {
  return element.evaluate((node) => {
    const style = getComputedStyle(node)
    const size = parseFloat(style.fontSize)
    return {
      serif: style.fontFamily.includes('Georgia'),
      size,
      leading: Math.round((parseFloat(style.lineHeight) / size) * 100) / 100,
    }
  })
}

const paragraph = (page: Page) => page.getByTestId('post-blocks').first().locator('p').first()
const html = (page: Page) => page.locator('html')

test('без выбора пост набран обычным шрифтом и размером, и у гостя, и у вошедшего', async ({ page }) => {
  await page.goto(titled)
  expect(await typeOf(paragraph(page))).toEqual({ serif: false, size: 18, leading: 1.7 })
  await signIn(page)
  await page.goto(titled)
  await waitForHydration(page)
  expect(await typeOf(paragraph(page))).toEqual({ serif: false, size: 18, leading: 1.7 })
  await expect(html(page)).not.toHaveAttribute('data-reading-font')
  await expect(html(page)).not.toHaveAttribute('data-reading-size')
})

test('выбор меняет все посты с первой отрисовки, на другом устройстве тоже, а интерфейс — нет', async ({
  page,
  browser,
  baseURL,
}) => {
  const person = newPerson()
  await signIn(page, person)
  await page.goto(titled)
  const comment = page.getByTestId('comment').first()
  const commentBefore = await typeOf(comment)
  const interfaceBefore = await typeOf(comment.getByRole('button').first())

  await openSettings(page)
  await choose(page, 'С засечками')
  await choose(page, 'Очень крупный')
  const large = { serif: true, size: 22, leading: 1.7 }
  expect(await typeOf(page.getByTestId('reading-sample').locator('p'))).toEqual(large)

  const { viewport, hasTouch, isMobile, userAgent, deviceScaleFactor } = test.info().project.use
  const context = await browser.newContext({
    baseURL,
    viewport,
    hasTouch,
    isMobile,
    userAgent,
    deviceScaleFactor,
    serviceWorkers: 'block',
  })
  try {
    await context.addCookies([{ name: 'cookie_consent', value: 'v1.analytics-0', url: baseURL! }])
    const device = await context.newPage()
    // The site's scripts never come: what the page shows is the server's markup alone. They are blocked before
    // signing in (a chain of server redirects): blocked later, a chunk the home page is still loading fails and
    // Nuxt reloads the page, which aborts the next navigation.
    await device.route(/\/_nuxt\/.*\.js$/, (route) => route.abort())
    await signIn(device, person)
    await device.goto(titled)
    expect(await typeOf(paragraph(device))).toEqual(large)
    expect((await typeOf(device.getByTestId('post-title'))).serif).toBe(true)
    expect((await typeOf(device.locator('body'))).size).toBe(16)
    await device.goto('/new')
    expect(await typeOf(device.getByTestId('feed-card').locator('.post-blocks').first())).toEqual(large)
    await device.unrouteAll({ behavior: 'wait' })

    // Hydration and the settings read after it leave the page as it was drawn.
    const read = device.waitForResponse((response) => response.url().endsWith('/bff/preferences'))
    await device.goto(titled)
    await waitForHydration(device)
    await read
    expect(await typeOf(paragraph(device))).toEqual(large)
    expect(await typeOf(device.getByTestId('comment').first().getByRole('button').first())).toEqual(
      interfaceBefore,
    )
    expect(await typeOf(device.getByTestId('comment').first())).toEqual(commentBefore)
  } finally {
    await context.close()
  }
})

test('переключатель темы не сбрасывает шрифт и размер', async ({ page }) => {
  await signIn(page)
  await openSettings(page)
  await choose(page, 'С засечками')
  await choose(page, 'Мелкий')
  await page.goto(isTouch() ? '/menu' : '/about')
  await waitForHydration(page)
  const saved = page.waitForResponse((response) => response.url().endsWith('/bff/preferences/general'))
  await press(page.getByTestId('theme-switch').filter({ visible: true }).getByTitle('Тёмная'))
  expect((await saved).status()).toBe(204)

  await page.goto(titled)
  await expect(html(page)).toHaveAttribute('data-theme', 'dark')
  expect(await typeOf(paragraph(page))).toEqual({ serif: true, size: 16, leading: 1.7 })
  // The editor shows the text as it is read.
  await page.goto('/write')
  const typed = page.locator('.ce-paragraph').first()
  await expect(typed).toBeVisible()
  expect(await typeOf(typed)).toMatchObject({ serif: true, size: 16 })
  await openSettings(page)
  for (const name of ['Тёмная', 'С засечками', 'Мелкий'])
    await expect(page.getByTestId('general-settings').getByRole('radio', { name, exact: true })).toBeChecked()
})

test('самый крупный текст не раздвигает страницу; код, опрос и таблица — прежнего размера', async ({
  page,
}) => {
  await signIn(page)
  const parts = [
    { path: post('cb'), part: '.code-block pre' },
    { path: '/u/boris/0195f3a0-0000-7000-8000-0000000000cc', part: '.poll-block' },
    { path: post('cf'), part: '.table-block table' },
  ]
  const before: number[] = []
  for (const { path, part } of parts) {
    await page.goto(path)
    before.push((await typeOf(page.locator(part).first())).size)
  }
  await openSettings(page)
  await choose(page, 'С засечками')
  await choose(page, 'Очень крупный')
  await expectNoHorizontalScroll(page)
  for (const [at, { path, part }] of parts.entries()) {
    await page.goto(path)
    const type = await typeOf(page.locator(part).first())
    expect(type.size).toBe(before[at])
    // A table is the author's text, the others are not.
    expect(type.serif).toBe(part.startsWith('.table-block'))
    await expectNoHorizontalScroll(page)
  }
  await page.goto(titled)
  await waitForHydration(page)
  await paragraph(page).evaluate(
    (node) => (node.textContent = 'Превысокомногорассмотрительствующий'.repeat(4)),
  )
  await expectNoHorizontalScroll(page)
})

test('арабский текст набран тем же насхом при шрифте с засечками', async ({ page }) => {
  await signIn(page)
  await openSettings(page)
  await choose(page, 'С засечками')
  await choose(page, 'Крупный')
  await page.goto(post('c9'))
  const arabic = page.locator('.post-blocks > p').first()
  expect(await typeOf(arabic)).toEqual({ serif: true, size: 20, leading: 1.7 })
  await page.evaluate(() => document.fonts.ready)
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('DOM.enable')
  await cdp.send('CSS.enable')
  const { root } = await cdp.send('DOM.getDocument')
  const { nodeId } = await cdp.send('DOM.querySelector', {
    nodeId: root.nodeId,
    selector: '.post-blocks > p',
  })
  const { fonts } = await cdp.send('CSS.getPlatformFontsForNode', { nodeId })
  expect(fonts.map((font) => font.familyName)).toContain('Noto Naskh Arabic')
})

test.describe('сбои', () => {
  test.use({ missingResources: ['/bff/preferences', '/bff/preferences/general'] })

  test('несохранённый выбор возвращается, а непрочитанные настройки можно запросить снова', async ({
    page,
  }) => {
    await signIn(page)
    await page.route('**/bff/preferences', (route) => route.fulfill({ status: 502, body: '' }))
    await page.goto('/settings/general')
    await waitForHydration(page)
    const failed = page.getByTestId('settings-error')
    await expect(failed).toBeVisible()
    await page.unroute('**/bff/preferences')
    await press(failed.getByRole('button', { name: 'Повторить' }))
    const form = page.getByTestId('general-settings')
    await expect(form.getByRole('radio', { name: 'Без засечек' })).toBeChecked()

    await page.route('**/bff/preferences/general', (route) => route.fulfill({ status: 502, body: '' }))
    await press(form.getByText('С засечками', { exact: true }))
    await expect(page.getByText('Не удалось сохранить. Попробуйте ещё раз.')).toBeVisible()
    await expect(form.getByRole('radio', { name: 'Без засечек' })).toBeChecked()
    await expect(html(page)).not.toHaveAttribute('data-reading-font')
  })
})
