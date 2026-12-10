import { axeProblems } from './accessibility'
import { expect, expectNoHorizontalScroll, press, test, waitForHydration } from './fixtures'

// Guest comments from a channel's discussion group in Telegram (E19-14, FR-TG-6, ADR-0248) in both profiles against
// the fake API (e2e/fake-api.mjs): the titled post has two threads written here and one guest comment. The guest
// comment carries «из Telegram» with the Telegram icon, its author's name leads to Telegram in a new tab, and it has
// neither «Ответить» nor reactions; «Все | С платформы | Из Telegram» shows the two kinds together or apart. The
// server's refusal of a reply and of a reaction is tested by the backend (CommentApiTests, ReactionApiTests).

const titled = '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir'
const guestText = 'Комментарий из обсуждения канала'

test.describe('гостевые комментарии из Telegram', () => {
  test('помечены, ведут в Telegram, без ответа и реакций; показываются вместе или раздельно', async ({
    page,
  }) => {
    await page.goto(titled)
    await waitForHydration(page)
    const comments = page.getByTestId('comments')
    const threads = comments.getByTestId('comment-tree').locator(':scope > li > [data-testid="comment-text"]')
    const guest = comments.getByRole('listitem').filter({ hasText: guestText })

    await expect(guest).toBeVisible()
    await expect(guest.getByTestId('telegram-mark')).toContainText('из Telegram')
    const author = guest.getByRole('link', { name: 'Гость из канала' })
    await expect(author).toHaveAttribute('href', 'https://t.me/example/1')
    await expect(author).toHaveAttribute('target', '_blank')
    await expect(guest.getByTestId('comment-reply')).toHaveCount(0)
    await expect(guest.getByTestId('reaction-row')).toHaveCount(0)
    // A comment written here keeps its own.
    const native = comments.getByRole('listitem').filter({ hasText: 'Вторая ветка' }).first()
    await expect(native.getByTestId('telegram-mark')).toHaveCount(0)
    await expect(native.getByTestId('comment-reply').first()).toBeVisible()
    await expect(native.getByTestId('reaction-row').first()).toBeVisible()

    const origin = comments.getByRole('group', { name: 'Откуда комментарии' })
    const all = origin.getByRole('button', { name: 'Все' })
    await expect(all).toHaveAttribute('aria-pressed', 'true')
    await expect(threads).toHaveCount(3)

    await press(origin.getByRole('button', { name: 'Из Telegram' }))
    await expect(threads).toHaveText([guestText])

    await press(origin.getByRole('button', { name: 'С платформы' }))
    await expect(threads).toHaveCount(2)
    await expect(comments.getByText(guestText)).toHaveCount(0)
    await expect(comments.getByText('Второй уровень')).toBeVisible()

    await press(all)
    await expect(threads).toHaveCount(3)
    await expectNoHorizontalScroll(page)
    expect(await axeProblems(page), 'axe').toEqual([])
  })
})
