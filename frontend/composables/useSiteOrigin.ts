// The origin of the site's canonical addresses (E17-02, ADR-0208): the one of NUXT_PUBLIC_SITE_URL, whatever host the
// request came to; without the setting, the request's own.
import { canonicalOrigin } from '~/utils/share'

export function useSiteOrigin(): string {
  return canonicalOrigin(useRuntimeConfig().public.siteUrl, useRequestURL().origin)
}
