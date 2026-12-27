import {
  box,
  expect,
  expectNoHorizontalScroll,
  isTouch,
  press,
  signIn,
  test,
  waitForHydration,
} from './fixtures'

// The narrowest phones (320 px) and the widths between the two profiles, which only show 1440 and 390 px: no page
// scrolls sideways, nothing to press stands off the screen, what stands outside the cards keeps its side margins.
const post = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const stats = '/stats/0195f3a0-0000-7000-8000-0000000000c1'
const pages = [
  '/',
  post,
  '/u/anna',
  '/books',
  '/topics',
  '/rating',
  '/subscriptions',
  '/notifications',
  stats,
]
const narrow = { width: 320, height: 700 }

test.describe('узкий экран', () => {
  test('страницы не прокручиваются вбок ни на одной ширине', async ({ page }) => {
    await signIn(page)
    for (const path of pages) {
      await page.goto(path)
      await waitForHydration(page)
      for (const width of [320, 360, 768, 1024]) {
        await page.setViewportSize({ width, height: 800 })
        await expect(async () => expectNoHorizontalScroll(page), `${path} at ${width}`).toPass()
      }
    }
  })

  test('поля поиска и заголовки не прижаты к краям экрана', async ({ page }) => {
    await page.setViewportSize(narrow)
    await signIn(page)
    for (const [path, field] of [
      ['/topics', page.getByTestId('topic-search')],
      ['/rating', page.getByTestId('rating-search').getByRole('searchbox')],
      ['/subscriptions', page.getByTestId('subscriptions').getByRole('searchbox')],
      [stats, page.getByTestId('stats-totals')],
    ] as const) {
      await page.goto(path)
      const { x, width } = await box(field)
      expect(x, path).toBeGreaterThanOrEqual(16)
      expect(x + width, path).toBeLessThanOrEqual(narrow.width - 16)
    }
  })

  test('редактор закрывается: все кнопки шапки на экране', async ({ page }) => {
    await page.setViewportSize(narrow)
    await signIn(page)
    await page.goto('/write')
    await waitForHydration(page)
    for (const name of ['editor-undo', 'editor-close']) {
      const { x, width } = await box(page.getByTestId(name))
      expect(x + width).toBeLessThanOrEqual(narrow.width)
    }
    await press(page.getByTestId('editor-close'))
    await expect(page.getByTestId('editor-window')).toHaveCount(0)
  })

  test('имя автора глубокого ответа и набор реакций помещаются', async ({ page }) => {
    await page.setViewportSize(narrow)
    await signIn(page)
    await page.goto(post)
    await waitForHydration(page)
    const authors = page.getByTestId('comment-author')
    await expect(authors.first()).toBeVisible()
    // One line of the name: the letters do not stand in a column.
    for (const author of await authors.all()) expect((await box(author)).height).toBeLessThan(40)

    const choose = page.getByRole('button', { name: 'Выбрать реакцию' }).last()
    await choose.focus()
    await choose.press('Enter')
    const picker = page.getByTestId('reaction-picker')
    await expect(picker.getByTestId('reaction-option-sad')).toBeVisible()
    await expect(async () => {
      const { x, width } = await box(picker)
      expect(x).toBeGreaterThanOrEqual(0)
      expect(x + width).toBeLessThanOrEqual(narrow.width)
    }).toPass()
    await expectNoHorizontalScroll(page)
  })
})

test('плавающая «Написать» не закрывает формы входа и регистрации', async ({ page }) => {
  test.skip(!isTouch(), 'плавающая кнопка есть только на телефоне')
  await page.goto('/')
  await expect(page.getByTestId('write-button')).toBeVisible()
  for (const path of ['/login', '/register']) {
    await page.goto(path)
    await expect(page.getByTestId('write-button')).toHaveCount(0)
  }
})

test('меню уведомления стоит у правого края строки и в окошке колокольчика', async ({ page }) => {
  test.skip(isTouch(), 'окошко колокольчика есть только на широком экране')
  await signIn(page)
  await page.goto('/')
  await waitForHydration(page)
  await press(page.getByTestId('shell-header').getByRole('button', { name: /^Уведомления/u }))
  const row = page.getByTestId('notification').filter({ has: page.getByTestId('notification-menu') })
  const item = await box(row.first())
  const menu = await box(row.first().getByTestId('notification-menu'))
  expect(menu.x + menu.width).toBeGreaterThan(item.x + item.width - 24)
  expect(menu.y).toBeLessThan(item.y + 24)
})
