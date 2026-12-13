import { expect, test } from './fixtures'

// The CSRF check of the site's own server routes (E17-06, ADR-0263, server/middleware/0.csrf.ts) on the built site: a
// write that a browser sent from another origin is refused before it reaches the route; the same write from the site
// itself, and a read from anywhere, pass. The rules themselves: tests/csrf.spec.ts.
test.describe('защита от подделки запросов', () => {
  test('запись с чужого источника отклоняется, со своего проходит', async ({ request }) => {
    const report = { data: { kind: 'nothing' } }
    const forged = await request.post('/bff/views', {
      ...report,
      headers: { 'sec-fetch-site': 'cross-site' },
    })
    expect(forged.status()).toBe(403)
    const sibling = await request.post('/bff/views', {
      ...report,
      headers: { origin: 'https://evil.example' },
    })
    expect(sibling.status()).toBe(403)

    const own = await request.post('/bff/views', { ...report, headers: { 'sec-fetch-site': 'same-origin' } })
    expect(own.status()).not.toBe(403)
    const read = await request.get('/bff/topics', { headers: { 'sec-fetch-site': 'cross-site' } })
    expect(read.status()).not.toBe(403)
  })
})
