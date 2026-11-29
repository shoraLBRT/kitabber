// The Content-Security-Policy of every page the site renders (#497, ADR-0141). A new nonce per page goes on the
// inline scripts Nuxt puts in the head and at the end of the body (its payload and config) and into the header;
// the app's own markup (posts, comments, teleports) never gets it, so a script that reached it does not run.
// NUXT_CSP_MODE: enforce (default), report-only, off (`nuxt dev`); origins come from the runtime config.
import { addNonce, buildCsp, cspHeaderName, isFramedBySelf, newNonce } from '../utils/csp'

export default defineNitroPlugin((nitroApp) => {
  nitroApp.hooks.hook('render:html', (html, { event }) => {
    const header = cspHeaderName(String(useRuntimeConfig(event).csp.mode))
    if (header === null) return
    const nonce = newNonce()
    event.context.cspNonce = nonce
    html.head = html.head.map((chunk) => addNonce(chunk, nonce))
    html.bodyAppend = html.bodyAppend.map((chunk) => addNonce(chunk, nonce))
  })

  nitroApp.hooks.hook('render:response', (response, { event }) => {
    const nonce = event.context.cspNonce
    if (nonce === undefined) return
    const config = useRuntimeConfig(event)
    const header = cspHeaderName(String(config.csp.mode))!
    response.headers = {
      ...response.headers,
      [header]: buildCsp({
        nonce,
        apiBase: String(config.public.apiBase),
        issuer: String(config.oidc.issuer),
        imageOrigins: String(config.csp.imageOrigins),
        framedBySelf: isFramedBySelf(event.path),
      }),
    }
  })
})
