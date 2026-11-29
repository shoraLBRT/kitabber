// The section «Подписки» (E11-05, FR-SUB, ADR-0130): GET /api/v1/subscriptions — the person's own blogs and topics,
// the newest subscriptions first, searched by name or address (`q`) and narrowed to blogs or topics (`type`) — and
// POST /api/v1/subscriptions/unsubscribe, which drops up to 100 of them in one action. Both need the person's token.
import type { ApiClient, components } from './client'
import type { SubscriptionCard, SubscriptionListPage } from './subscriptions'

export const subscriptionsPath = '/subscriptions'

/** A search is at most this many characters, as the API checks. */
export const ownSubscriptionQueryMaxLength = 50

/** One unsubscribe takes at most this many subscriptions, as the API checks. */
export const bulkUnsubscribeMax = 100

/** Which subscriptions the section shows: all, the blogs of people or the topics. */
export type OwnSubscriptionKind = 'all' | 'personal' | 'topic'

export const ownSubscriptionKinds: readonly OwnSubscriptionKind[] = ['all', 'personal', 'topic']

export type BulkUnsubscribeResult = components['schemas']['BulkUnsubscribeResult']

export type OwnSubscriptionLookup = { status: 'found'; page: SubscriptionListPage } | { status: 'error' }

/** The query of a page: the search, the kind and the cursor of the page before; empty values are left out. */
export function ownSubscriptionQuery(search: string, kind: OwnSubscriptionKind, cursor?: string | null) {
  const q = search.trim()
  return {
    ...(q ? { q } : {}),
    ...(kind !== 'all' ? { type: kind } : {}),
    ...(cursor ? { cursor } : {}),
  }
}

/** One page of the person's own subscriptions. */
export async function loadOwnSubscriptions(
  client: ApiClient,
  search: string,
  kind: OwnSubscriptionKind,
  cursor?: string | null,
): Promise<OwnSubscriptionLookup> {
  try {
    const { data } = await client.GET('/api/v1/subscriptions', {
      params: { query: ownSubscriptionQuery(search, kind, cursor) },
    })
    return data ? { status: 'found', page: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The outcome of an unsubscribe: how many went, or the person is signed out, or it failed. */
export type BulkUnsubscribeOutcome =
  { status: 'done'; unsubscribed: number } | { status: 'unauthorized' } | { status: 'error' }

/** Unsubscribes from the blogs and topics `blogIds` at once (at most `bulkUnsubscribeMax`). */
export async function unsubscribeMany(client: ApiClient, blogIds: string[]): Promise<BulkUnsubscribeOutcome> {
  try {
    const { data, response } = await client.POST('/api/v1/subscriptions/unsubscribe', { body: { blogIds } })
    if (data) return { status: 'done', unsubscribed: data.unsubscribed }
    return response.status === 401 ? { status: 'unauthorized' } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The rows left after an unsubscribe: the ones that went are dropped. */
export function withoutCards(cards: SubscriptionCard[], gone: readonly string[]): SubscriptionCard[] {
  const dropped = new Set(gone)
  return cards.filter((card) => !dropped.has(card.id))
}
