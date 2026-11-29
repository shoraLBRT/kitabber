// The privacy of the own blog (E04-10, FR-PROFILE, ADR-0128): «Скрытый профиль» and «Показывать посты всем». The calls
// need the person's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/profile-privacy (server/routes/bff/profile-privacy.*.ts).
import type { ApiClient, components } from './client'

export type ProfilePrivacy = components['schemas']['ProfilePrivacy']

/** GET /profiles/me/privacy; null without a session or on a failure. */
export async function ownPrivacy(client: ApiClient): Promise<ProfilePrivacy | null> {
  try {
    const { data } = await client.GET('/api/v1/profiles/me/privacy')
    return data ?? null
  } catch {
    return null
  }
}

/** PUT /profiles/me/privacy: the saved privacy, or null when it was not saved. */
export async function saveOwnPrivacy(
  client: ApiClient,
  input: ProfilePrivacy,
): Promise<ProfilePrivacy | null> {
  try {
    const { data } = await client.PUT('/api/v1/profiles/me/privacy', { body: input })
    return data ?? null
  } catch {
    return null
  }
}

export interface PrivacyApi {
  load(): Promise<ProfilePrivacy | null>
  save(input: ProfilePrivacy): Promise<ProfilePrivacy | null>
}

/** The browser's calls, through the site's server. */
export function privacyApi(): PrivacyApi {
  return {
    load: () => $fetch<ProfilePrivacy>('/bff/profile-privacy').catch(() => null),
    save: (input) =>
      $fetch<ProfilePrivacy>('/bff/profile-privacy', { method: 'PUT', body: input }).catch(() => null),
  }
}
