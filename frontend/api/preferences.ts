// The settings of the signed-in account that every device applies (E04-08, ADR-0070): the colour theme and
// the reading font and size of «Основные» among them. They need the person's access token, which only the site's server holds (ADR-0018), so the server calls
// the API (server/routes/bff/preferences) and the browser asks the server.
import type { ApiClient, components } from './client'
import { isMyFeedSort, type MyFeedSort } from './feeds'
import type { Reading } from '../composables/useReading'
import type { ThemeChoice } from '../composables/useTheme'

export type Preferences = components['schemas']['PreferencesView']

/** A change of «Основные»: only the settings given change, the others stay (E02-09, ADR-0230). */
export type GeneralChange = Partial<Reading & { theme: ThemeChoice }>

/** The section «Ленты» as it is saved (E08-13, ADR-0110). */
export type FeedPreferences = components['schemas']['FeedPreferencesView']

/** The feeds the home page can open. */
export const homeFeeds = ['popular', 'fresh', 'my'] as const
export type HomeFeed = (typeof homeFeeds)[number]

/** Where the home page sends a person whose home feed is not «Популярное» (ADR-0110); `null` keeps them on `/`. */
export function homeFeedPath(preferences: Preferences | null): string | null {
  switch (preferences?.feeds?.homeFeed) {
    case 'fresh':
      return '/new'
    case 'my':
      return '/my'
    default:
      return null
  }
}

/** What the browser uses: the saved settings (null when they could not be read) and the save of a section. */
export interface PreferencesApi {
  load(): Promise<Preferences | null>
  saveGeneral(change: GeneralChange): Promise<boolean>
  saveFeeds(feeds: FeedPreferences): Promise<boolean>
}

/** GET /api/v1/preferences/me with the person's token; null on a failure. */
export async function ownPreferences(client: ApiClient): Promise<Preferences | null> {
  try {
    const { data } = await client.GET('/api/v1/preferences/me')
    return data ?? null
  } catch {
    return null
  }
}

/** PUT /api/v1/preferences/me/general with the person's token: the API's status, 0 when it could not be reached. */
export async function saveOwnGeneral(
  client: ApiClient,
  change: { theme?: string; readingFont?: string; readingSize?: string },
): Promise<number> {
  try {
    const { response } = await client.PUT('/api/v1/preferences/me/general', { body: change })
    return response.status
  } catch {
    return 0
  }
}

/** The calls as the browser makes them: through the site's own server. */
export function preferencesApi(): PreferencesApi {
  return {
    load: () => $fetch<Preferences>('/bff/preferences').catch(() => null),
    saveGeneral: (change) =>
      $fetch('/bff/preferences/general', { method: 'PUT', body: change }).then(
        () => true,
        () => false,
      ),
    saveFeeds: (feeds) =>
      $fetch('/bff/preferences/feeds', { method: 'PUT', body: feeds }).then(
        () => true,
        () => false,
      ),
  }
}

/**
 * PUT /api/v1/preferences/me/feeds with the person's token (E08-07, ADR-0106; E08-13, ADR-0110): the rating filter of
 * «Свежее» (`null` for every post) and, when given, the home feed, the video autoplay and the hiding of viewed posts (E08-10, ADR-0195); left out, they stay. The
 * API's status, 0 when it could not be reached.
 */
export async function saveOwnFeeds(
  client: ApiClient,
  feeds: { freshMinRating: number | null; homeFeed?: string; autoplayVideo?: boolean; hideViewed?: boolean },
): Promise<number> {
  try {
    const { response } = await client.PUT('/api/v1/preferences/me/feeds', { body: feeds })
    return response.status
  } catch {
    return 0
  }
}

/** The saved order of «Моя лента» (E08-04a, ADR-0089); by date when the settings could not be read. */
export function accountMyFeedSort(preferences: Preferences | null): MyFeedSort {
  const saved = preferences?.feeds?.myFeedSort
  return isMyFeedSort(saved) ? saved : 'date'
}

/**
 * PUT /api/v1/preferences/me/feeds/my with the person's token (E08-04a, ADR-0089): only the order of «Моя лента»
 * changes. The API's status, 0 when it could not be reached.
 */
export async function saveOwnMyFeedSort(client: ApiClient, sort: string | null): Promise<number> {
  try {
    const { response } = await client.PUT('/api/v1/preferences/me/feeds/my', { body: { sort } })
    return response.status
  } catch {
    return 0
  }
}

/** Who may write to the person in private messages (E13-08, ADR-0204). */
export const incomingMessages = ['everyone', 'subscriptions', 'nobody'] as const
export type IncomingMessages = (typeof incomingMessages)[number]

/** PUT /api/v1/preferences/me/messages with the person's token: the API's status, 0 when it could not be reached. */
export async function saveOwnMessages(client: ApiClient, incoming: string | null): Promise<number> {
  try {
    const { response } = await client.PUT('/api/v1/preferences/me/messages', { body: { incoming } })
    return response.status
  } catch {
    return 0
  }
}

/** «Кто может писать мне» as the settings read and save it: null when it could not be read, false when not saved. */
export interface MessagePrivacyApi {
  load(): Promise<IncomingMessages | null>
  save(incoming: IncomingMessages): Promise<boolean>
}

/** The browser's calls, through the site's own server (/bff/preferences). */
export function messagePrivacyApi(): MessagePrivacyApi {
  return {
    load: () =>
      $fetch<Preferences>('/bff/preferences').then(
        (saved) =>
          (incomingMessages as readonly string[]).includes(saved?.messages?.incoming ?? '')
            ? (saved.messages.incoming as IncomingMessages)
            : 'everyone',
        () => null,
      ),
    save: (incoming) =>
      $fetch('/bff/preferences/messages', { method: 'PUT', body: { incoming } }).then(
        () => true,
        () => false,
      ),
  }
}
