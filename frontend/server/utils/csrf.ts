// The CSRF check of the site's own server routes (E17-06, ADR-0263). The session cookie is SameSite=Lax, so another
// site's form or script does not carry it; this check also refuses a write from a sibling subdomain (same site, other
// origin) and does not depend on the cookie alone. A browser tells where a request comes from by Sec-Fetch-Site, an
// older one by Origin; a request with neither (curl, the server's own calls, the e2e helpers) is no browser forgery.

const safeMethods = new Set(['GET', 'HEAD', 'OPTIONS'])

/** The paths whose writes are checked: the BFF and the sign-in routes. The mail providers' one-click unsubscription
 * (RFC 8058) comes from another origin on purpose and carries no cookie, so it is not among them. */
export function isGuardedPath(path: string): boolean {
  return path.startsWith('/bff/') || path.startsWith('/auth/')
}

export interface RequestOrigin {
  method: string
  /** Sec-Fetch-Site of the request, if any. */
  fetchSite?: string
  /** Origin of the request, if any. */
  origin?: string
  /** Host the request was sent to (the Host header). */
  host?: string
}

/** Whether a request is a write that a browser sent from another origin. */
export function isCrossOriginWrite(request: RequestOrigin): boolean {
  if (safeMethods.has(request.method.toUpperCase())) return false
  if (request.fetchSite) return request.fetchSite !== 'same-origin' && request.fetchSite !== 'none'
  if (!request.origin) return false
  if (request.origin === 'null') return true
  try {
    return new URL(request.origin).host !== (request.host ?? '').toLowerCase()
  } catch {
    return true
  }
}
