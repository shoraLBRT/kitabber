import { expect, expectNoHorizontalScroll, isTouch, press, test, waitForHydration } from './fixtures'

// The comment tree under a post (E09-02, FR-COMMENT, ADR-0054) in both profiles against the fake API
// (e2e/fake-api.mjs): nested branches with their lines, folding a branch, the deep replies loaded by the button on a
// wide screen, six levels at a time, the empty and failed states and a post with 1000 comments. A phone opens a deep
// branch on its own screen instead: e2e/comment-branch.spec.ts.

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const short = '/u/anna/0195f3a0-0000-7000-8000-0000000000c2'
const big = '/books/0195f3a0-0000-7000-8000-0000000000c3-knigi-oseni'
// The reads of the tree carry the order too (E09-04): «Популярные» unless the reader chose another.
const reads = (kind: string) =>
  kind === 'comments'
    ? ['comments?levels=6&sort=popular', 'comments?levels=3&sort=popular']
    : [`${kind}?levels=6`, `${kind}?levels=3`]

test.describe('дерево комментариев', () => {
  test('ветки вложены, сворачиваются и разворачиваются', async ({ page }) => {
    await page.goto(titled)
    await waitForHydration(page)
    const comments = page.getByTestId('comments')
    await expect(comments.getByRole('heading', { level: 2 })).toHaveText('Комментарии 11')
    // The page fits the phone: nothing, the action panel included, makes the layout wider than the window (#361).
    expect(await page.evaluate(() => window.innerWidth)).toBe(page.viewportSize()!.width)
    const first = comments.getByRole('listitem').filter({ hasText: 'Первый уровень' }).first()
    await expect(first.getByTestId('comment-author').first()).toHaveText('Анна')
    await expect(first).toHaveAttribute('aria-level', '1')
    await expect(first.getByRole('listitem').first()).toHaveAttribute('aria-level', '2')
    await expect(comments.getByText('Второй уровень')).toBeVisible()
    await expect(comments.getByText('Комментарий из обсуждения канала')).toBeVisible()
    await expect(comments.getByRole('link', { name: 'Гость из канала' })).toHaveAttribute(
      'href',
      'https://t.me/example/1',
    )

    const fold = first.getByRole('button', { name: 'Свернуть ветку: 6 ответов' })
    await expect(fold).toHaveAttribute('aria-expanded', 'true')
    await press(fold)
    await expect(comments.getByText('Второй уровень')).toHaveCount(0)
    await expect(comments.getByText('Ответ во второй ветке', { exact: true })).toBeVisible()

    const unfold = first.getByRole('button', { name: 'Развернуть · 6 ответов' })
    await expect(unfold).toHaveAttribute('aria-expanded', 'false')
    await press(unfold)
    await expect(comments.getByText('Второй уровень')).toBeVisible()
    await expectNoHorizontalScroll(page)
  })

  test('глубокие ответы подгружаются по кнопке', async ({ page }) => {
    test.skip(isTouch(), 'на телефоне глубокая ветка открывается отдельным экраном')
    await page.goto(titled)
    await waitForHydration(page)
    const comments = page.getByTestId('comments')
    await expect(comments.getByText('Первый уровень')).toBeVisible()
    await expect(comments.getByText('Седьмой уровень')).toHaveCount(0)

    // A wide screen reads six levels at a time and needs the button once.
    const more = comments.getByRole('button', { name: 'Показать ещё' })
    for (const level of ['Шестой уровень', 'Седьмой уровень']) {
      if (await comments.getByText(level).isVisible()) continue
      await expect(more).toHaveText(/Показать ещё \d+ ответ/)
      await press(more)
      await expect(comments.getByText(level)).toBeVisible()
    }
    await expect(more).toHaveCount(0)
    await expect(
      comments.getByRole('listitem').filter({ hasText: 'Седьмой уровень' }).last(),
    ).toHaveAttribute('aria-level', '7')
    await expectNoHorizontalScroll(page)
  })

  test('без комментариев — приглашение написать первым', async ({ page }) => {
    await page.goto(short)
    await waitForHydration(page)
    await expect(page.getByTestId('comments-empty')).toHaveText('Комментариев пока нет — будьте первым')
  })

  test.describe('сбой загрузки', () => {
    test.use({ missingResources: [...reads('comments'), ...reads('branch')] })

    test('дерево не загрузилось — пост остаётся, комментарии можно повторить', async ({ page }) => {
      let failures = 1
      await page.route(/\/api\/v1\/posts\/[^/]+\/comments\?/, async (route) => {
        if (failures-- > 0) return route.fulfill({ status: 503, json: { status: 503 } })
        return route.continue()
      })
      await page.goto(titled)
      await waitForHydration(page)
      await expect(page.getByTestId('comments').getByRole('alert')).toHaveText(
        'Не удалось загрузить комментарии.',
      )
      await expect(page.getByTestId('post-title')).toBeVisible()

      await press(page.getByTestId('comments').getByRole('button', { name: 'Повторить' }))
      await expect(page.getByTestId('comments').getByText('Первый уровень')).toBeVisible()
    })

    test('ветка не загрузилась — кнопка предлагает повторить', async ({ page }) => {
      test.skip(isTouch(), 'на телефоне глубокая ветка открывается отдельным экраном')
      let failures = 1
      await page.route(/\/api\/v1\/comments\/[^/]+\/branch\?/, async (route) => {
        if (failures-- > 0) return route.fulfill({ status: 503, json: { status: 503 } })
        return route.continue()
      })
      await page.goto(titled)
      await waitForHydration(page)
      const comments = page.getByTestId('comments')
      await press(comments.getByRole('button', { name: 'Показать ещё' }))
      await expect(comments.getByRole('alert')).toHaveText('Не удалось загрузить ответы.')

      await press(comments.getByRole('button', { name: 'Повторить' }))
      await expect(comments.getByRole('alert')).toHaveCount(0)
      await expect(comments.getByText('Шестой уровень')).toBeVisible()
    })
  })

  test('пост с 1000 комментариев открывается без зависаний', async ({ page }) => {
    // The number is in the annotations of every run and in the message of a failure: the reserve is seen, not guessed.
    const measured = (what: string, ms: number, limit: number) => {
      // The browser reports no task shorter than 50 ms: none at all is 0.
      const text = `${what}: ${Math.round(ms)} ms of ${limit} ms`
      test.info().annotations.push({ type: 'measured', description: text })
      expect(ms, text).toBeLessThan(limit)
    }

    // The opening is watched inside the page, until the whole tree is drawn and half a second has passed without a long
    // task (#449). Playwright keeps its hands off meanwhile: its trace copies all ~30 000 nodes before every step, a task
    // of 600–850 ms that is the test's and not the page's. So no step runs between the start of the opening and its end.
    await page.addInitScript(() => {
      const opening = new Promise<number>((resolve) => {
        let longest = 0
        let quietFrom = performance.now()
        const note = (entries: PerformanceEntryList) => {
          for (const entry of entries) {
            longest = Math.max(longest, entry.duration)
            quietFrom = Math.max(quietFrom, entry.startTime + entry.duration)
          }
        }
        const observer = new PerformanceObserver((list) => note(list.getEntries()))
        observer.observe({ type: 'longtask', buffered: true })
        const timer = setInterval(() => {
          const tree = document.querySelector('[data-testid="comment-tree"]')
          if (!tree || tree.hasAttribute('aria-busy')) quietFrom = performance.now()
          note(observer.takeRecords())
          if (performance.now() - quietFrom < 500) return
          clearInterval(timer)
          observer.disconnect()
          resolve(longest)
        }, 50)
      })
      ;(window as unknown as { __opening: Promise<number> }).__opening = opening
    })
    // The authors' names come with the tree (#367): Анна's profile read on its own (another part of the wide page may
    // ask for it) answers with another name, and her comments are still signed with the name the tree carries.
    await page.route('**/api/v1/profiles/by-account/0195f3a0-0000-7000-8000-000000000001', async (route) => {
      const response = await route.fetch()
      await route.fulfill({ response, json: { ...(await response.json()), name: 'Не из дерева' } })
    })
    await page.goto(big, { waitUntil: 'commit' })
    const longest = await page.evaluate(() => (window as unknown as { __opening: Promise<number> }).__opening)
    await waitForHydration(page)
    const comments = page.getByTestId('comments')
    await expect(comments.getByRole('heading', { level: 2 })).toHaveText('Комментарии 1 000')
    expect(await comments.getByTestId('comment').count()).toBeGreaterThanOrEqual(750)
    // The tree comes in parts (ADR-0235), so the page answers all along; drawn at once it took about 2000 ms in CI.
    measured('the longest task while the page opens', longest, 1000)
    await expect(comments.getByTestId('comment-author').filter({ hasText: 'Анна' }).first()).toBeVisible()
    await expect(comments.getByTestId('comment-author').filter({ hasText: 'Не из дерева' })).toHaveCount(0)

    // The fold is timed inside the page, from the first touch or press of the button to the frame after the tree
    // changed (#449): the time of the Playwright step mostly measured Playwright itself walking ~23 000 nodes.
    await page.evaluate(() => {
      const root = document.querySelector('[data-testid="comments"]')!
      const fold = new Promise<number>((resolve, reject) => {
        let started = 0
        const begin = () => {
          if (!started) started = performance.now()
        }
        for (const type of ['touchstart', 'pointerdown', 'mousedown', 'click'])
          root.addEventListener(type, begin, { capture: true, once: true })
        const observer = new MutationObserver(() => {
          if (!started || !root.querySelector('[data-testid="comment-expand"]')) return
          observer.disconnect()
          requestAnimationFrame(() => resolve(performance.now() - started))
        })
        observer.observe(root, { childList: true, subtree: true, attributes: true })
        setTimeout(() => reject(new Error('the branch did not fold in 10 s')), 10_000)
      })
      ;(window as unknown as { __fold: Promise<number> }).__fold = fold
    })
    await press(comments.getByTestId('comment-collapse').first())
    await expect(comments.getByTestId('comment-expand')).toHaveCount(1)
    const fold = await page.evaluate(() => (window as unknown as { __fold: Promise<number> }).__fold)
    measured('the fold of a branch', fold, 1000)
    await expectNoHorizontalScroll(page)
  })
})
