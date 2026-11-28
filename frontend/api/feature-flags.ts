// The flags of features (E01-14, ADR-0125): `GET /api/v1/feature-flags` gives every flag of the platform with its
// current value, and an operator switches one without a deploy. The site reads them once per page load
// (plugins/feature-flags.ts); a flag the API does not give, or a failed call, leaves the feature off.
import type { ApiClient } from './client'

/** The flags the site reads; each is off until the API says it is on. */
export interface FeatureFlags {
  /** «Редактировать» in the post's menu (ADR-0053). */
  postEdit: boolean
  /** «Пожаловаться» in the post's menu (ADR-0053, E15-02). */
  postReport: boolean
}

export const defaultFeatureFlags: Readonly<FeatureFlags> = Object.freeze({
  postEdit: false,
  postReport: false,
})

/** The site's flags from the API's answer: only a flag that is `true` there is on; unknown names are ignored. */
export function featureFlagsFrom(flags: Record<string, boolean> | undefined): FeatureFlags {
  const known = Object.keys(defaultFeatureFlags) as (keyof FeatureFlags)[]
  return Object.fromEntries(known.map((name) => [name, flags?.[name] === true])) as unknown as FeatureFlags
}

/** The current flags; every flag off when the API cannot be reached, so a feature is never shown by mistake. */
export async function loadFeatureFlags(client: ApiClient): Promise<FeatureFlags> {
  try {
    const { data } = await client.GET('/api/v1/feature-flags')
    return featureFlagsFrom(data?.flags)
  } catch {
    return { ...defaultFeatureFlags }
  }
}
