import { expect, test } from './fixtures'

// A post blocked on a request of an authority (E15-07, FR-MOD, ADR-0191) in both profiles against the fake API
// (e2e/fake-api.mjs): its address answers 451 with the placeholder that names who asked, to a guest and in a browser.
// That the API answers 451 to everyone, the author too, and that the ground goes to the journal is tested by the
// backend (LegalBlockApiTests); the block itself is put in the admin panel (admin/e2e/legal-blocks.spec.ts).

const address = '/u/anna/45145145-1451-4451-8451-451451451451-zapret'

test.describe('скрытие по требованию закона', () => {
  test('заблокированный пост отвечает 451 с заглушкой', async ({ browser, baseURL, request }) => {
    const blocked = await request.get(address, { maxRedirects: 0 })
    expect(blocked.status()).toBe(451)
    expect(await blocked.text()).toContain('Материал недоступен')

    // In a browser of its own: the 451 load is the failure the browser logs, and this page is not watched for it.
    const guest = await browser.newPage()
    await guest.goto(new URL(address, baseURL).href)
    await expect(guest.getByTestId('post-blocked')).toContainText('Материал недоступен')
    await expect(guest.getByTestId('post-blocked')).toContainText(
      'Доступ к материалу ограничен по требованию: Роскомнадзор.',
    )
    await guest.close()
  })
})
