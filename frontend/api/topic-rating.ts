// The topics of the section «Рейтинг» (E14-05, FR-SEARCH, ADR-0220): the catalogue of topics (ADR-0088) by subscribers or
// by activity, with the reader's subscriptions in the rows, so the browser asks through the site's own server
// (/bff/topic-rating), which adds the reader's token when there is one (ADR-0018).
import type { CatalogLookup, TopicCard, TopicOrder } from './topics'

/** The orders as the switch shows them; the first one is the default and is not written into the address. */
export const topicOrders: readonly TopicOrder[] = ['subscribers', 'activity']

/** The order an address carries; an unknown one is the default. */
export function topicOrderOf(value: unknown): TopicOrder {
  return topicOrders.find((order) => order === value) ?? 'subscribers'
}

/** The address of the topics in an order. */
export function topicRatingPath(order: TopicOrder): string {
  return order === 'subscribers' ? '/rating/topics' : `/rating/topics?order=${order}`
}

/** A row after «Подписаться» or its cancelling: the reader is counted among the subscribers once. */
export function withSubscription(topic: TopicCard, subscribed: boolean): TopicCard {
  if (topic.subscribed === subscribed) return topic
  return { ...topic, subscribed, subscriberCount: topic.subscriberCount + (subscribed ? 1 : -1) }
}

/** A page as the browser reads it: through the site's own server. */
export function fetchTopicRating(order: TopicOrder, cursor?: string): Promise<CatalogLookup> {
  return $fetch<CatalogLookup>('/bff/topic-rating', {
    query: { order, ...(cursor ? { cursor } : {}) },
  }).catch((): CatalogLookup => ({ status: 'error' }))
}
