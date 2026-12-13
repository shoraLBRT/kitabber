// A step of the sign-up or publishing funnel (E17-09, ADR-0268). Passed on to the API only when the visitor's
// `cookie_consent` allows «Аналитические» (ADR-0066) — the browser checks it too, this is the second gate — and never
// with the person's session: the API stores the step under a random attempt id alone. The address goes along only for
// the API's limit of writes per address (ADR-0016) and is not stored. The answer is always 204: a step is
// fire-and-forget.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { allowsFunnelSteps, forwardFunnelStep, parseFunnelStep } from '~/api/funnels'
import { consentCookieName } from '~/utils/cookie-consent'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const step = parseFunnelStep(await readBody<unknown>(event).catch(() => null))
  if (!step) throw createError({ statusCode: 400, message: 'Not a funnel step' })

  setResponseStatus(event, 204)
  if (!allowsFunnelSteps(getCookie(event, consentCookieName))) return null

  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for') ?? getRequestIP(event)),
  })
  try {
    await forwardFunnelStep(client, step)
  } catch {
    // The API being away costs this step, not the page.
  }
  return null
})
