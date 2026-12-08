// «Показывать, когда я онлайн» of the own blog (E04-09, ADR-0231). The calls need the person's access token, which only
// the site's server holds (ADR-0018), so the browser goes through /bff/blog-presence
// (server/routes/bff/blog-presence.*.ts). The statuses themselves come over the realtime channel (usePresence.ts).
import type { ApiClient } from './client'

/** GET /profiles/me/presence: whether others see the person online; null without a session or on a failure. */
export async function ownShowOnline(client: ApiClient): Promise<boolean | null> {
  try {
    const { data } = await client.GET('/api/v1/profiles/me/presence')
    return data?.showOnline ?? null
  } catch {
    return null
  }
}

/** PUT /profiles/me/presence: the saved choice, or null when it was not saved. */
export async function saveOwnShowOnline(client: ApiClient, showOnline: boolean): Promise<boolean | null> {
  try {
    const { data } = await client.PUT('/api/v1/profiles/me/presence', { body: { showOnline } })
    return data?.showOnline ?? null
  } catch {
    return null
  }
}

export interface BlogPresenceApi {
  load(): Promise<boolean | null>
  save(showOnline: boolean): Promise<boolean | null>
}

/** The browser's calls, through the site's server. */
export function blogPresenceApi(): BlogPresenceApi {
  const path = '/bff/blog-presence'
  return {
    load: () =>
      $fetch<{ showOnline: boolean }>(path)
        .then((data) => data.showOnline)
        .catch(() => null),
    save: (showOnline) =>
      $fetch<{ showOnline: boolean }>(path, { method: 'PUT', body: { showOnline } })
        .then((data) => data.showOnline)
        .catch(() => null),
  }
}
