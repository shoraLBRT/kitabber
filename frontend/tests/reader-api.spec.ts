import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import { loadFreshFeed } from '../api/feeds'
import { createApiClient } from '../api/client'
import { useReaderApi } from '../composables/useReaderApi'

// Who answers a public read that depends on the reader (ADR-0223): the site's server for a signed-in person, the API
// itself for a guest. The routes of the site are in e2e/reader-exclusions.spec.ts.
const asked: string[] = []
const account = ref({ signedIn: false })
const origin = 'http://site.test'

beforeEach(() => {
  asked.length = 0
  account.value = { signedIn: false }
  // A browser resolves the site's path against the page.
  const BrowserRequest = globalThis.Request
  vi.stubGlobal(
    'Request',
    class extends BrowserRequest {
      constructor(input: string, init?: RequestInit) {
        super(new URL(input, origin).href, init)
      }
    },
  )
  vi.stubGlobal('fetch', (request: Request) => {
    asked.push(request.url)
    return Promise.resolve(Response.json({ items: [], nextCursor: null }))
  })
  vi.stubGlobal('useAccount', () => account)
  vi.stubGlobal('useNuxtApp', () => ({ $api: createApiClient({ baseUrl: 'http://api.test' }) }))
})

afterEach(() => vi.unstubAllGlobals())

describe('useReaderApi', () => {
  it('asks the API directly for a guest and through the site for a signed-in person, as the account is now', async () => {
    const api = useReaderApi()
    await loadFreshFeed(api(), 'Mg', 5)
    account.value = { signedIn: true }
    expect(await loadFreshFeed(api(), 'Mg', 5)).toEqual({
      status: 'found',
      page: { items: [], nextCursor: null },
    })
    account.value = { signedIn: false }
    await loadFreshFeed(api())
    expect(asked).toEqual([
      'http://api.test/api/v1/feeds/fresh?cursor=Mg&minRating=5',
      'http://site.test/bff/reader/api/v1/feeds/fresh?cursor=Mg&minRating=5',
      'http://api.test/api/v1/feeds/fresh',
    ])
  })
})
