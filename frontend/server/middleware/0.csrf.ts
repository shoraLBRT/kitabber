// Refuses a write to the BFF or the sign-in routes that a browser sent from another origin (E17-06, ADR-0263,
// server/utils/csrf.ts). Runs before the session is read, so a forged request touches nothing.
export default defineEventHandler((event) => {
  if (!isGuardedPath(event.path)) return
  const forged = isCrossOriginWrite({
    method: event.method,
    fetchSite: getRequestHeader(event, 'sec-fetch-site'),
    origin: getRequestHeader(event, 'origin'),
    host: getRequestHeader(event, 'host'),
  })
  if (forged) throw createError({ statusCode: 403, statusMessage: 'Cross-origin request refused' })
})
