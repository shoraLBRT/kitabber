// The Content-Security-Policy of the site's pages (#497, ADR-0141). Built per request from the runtime config: the
// nonce is new on every page, the origins differ between the stand, the developer's machine and the e2e run.
import { randomBytes } from 'node:crypto'
import { embedFrameOrigins } from '../../utils/embeds'

/** How the policy is sent: enforced, only reported (the browser logs, nothing is blocked) or not at all. */
export type CspMode = 'enforce' | 'report-only' | 'off'

export interface CspSettings {
  /** The nonce of this page's own inline scripts (Nuxt's payload and config). */
  nonce: string
  /** The API's origin for the browser (public.apiBase); '' when the API is on the site's origin. */
  apiBase: string
  /** The OpenID Connect provider (oidc.issuer): sign-out is a form POST that the site redirects there. */
  issuer: string
  /** More origins of pictures (imgproxy or a CDN in front of it on another origin), comma separated. */
  imageOrigins: string
  /**
   * The page may be framed by the site itself: only the preview of a post (E05-23, ADR-0149), which the editor frames
   * at the width of a phone. Every other page keeps `frame-ancestors 'none'`.
   */
  framedBySelf?: boolean
}

/** The pages the site itself may frame (ADR-0149): the preview of a post, /write/preview/<id>. */
export function isFramedBySelf(path: string): boolean {
  return path.startsWith('/write/preview/')
}

/** The origin of an http(s) address, or null for '' and anything else. */
export function originOf(address: string): string | null {
  try {
    const url = new URL(address.trim())
    return url.protocol === 'http:' || url.protocol === 'https:' ? url.origin : null
  } catch {
    return null
  }
}

/** The same origin over WebSockets (the realtime hub, ADR-0019): http → ws, https → wss. */
function webSocketOf(origin: string): string {
  return origin.replace(/^http/, 'ws')
}

function unique(values: (string | null)[]): string[] {
  return [...new Set(values.filter((value): value is string => value !== null))]
}

/** The policy's text: one directive per kind of resource, the site's origin first, nothing from elsewhere unless named. */
export function buildCsp(settings: CspSettings): string {
  const api = originOf(settings.apiBase)
  const issuer = originOf(settings.issuer)
  const images = settings.imageOrigins.split(',').map(originOf)
  const directives: [string, string[]][] = [
    ['default-src', ["'self'"]],
    // Nuxt's own scripts are files of the site; its inline payload and config carry the nonce. Nothing else runs.
    ['script-src', ["'self'", `'nonce-${settings.nonce}'`]],
    // Vue binds style attributes and Editor.js adds its <style>: inline styles stay allowed (no script runs from CSS).
    ['style-src', ["'self'", "'unsafe-inline'"]],
    // data: — the placeholders drawn in CSS; blob: — previews of a chosen file before it is uploaded.
    ['img-src', unique(["'self'", 'data:', 'blob:', api, ...images])],
    ['font-src', ["'self'"]],
    // The browser's API calls and the realtime hub over WebSockets.
    ['connect-src', unique(["'self'", api, api && webSocketOf(api)])],
    // HLS video (ADR-0137): playlists and segments from the API, played through MediaSource (blob:).
    ['media-src', unique(["'self'", 'blob:', api])],
    // hls.js runs its demuxer in a worker made from a blob.
    ['worker-src', ["'self'", 'blob:']],
    // The site's own preview of a post (ADR-0149) and the players of the embed block (ADR-0140). The editor is reached
    // by moving inside the app, so its page keeps the policy of the first page opened: 'self' is on every page.
    ['frame-src', ["'self'", ...embedFrameOrigins]],
    ['frame-ancestors', [settings.framedBySelf ? "'self'" : "'none'"]],
    ['object-src', ["'none'"]],
    ['base-uri', ["'self'"]],
    // Sign-out posts to the site, which redirects the browser to the provider's end of session.
    ['form-action', unique(["'self'", issuer])],
  ]
  return directives.map(([name, sources]) => `${name} ${sources.join(' ')}`).join('; ')
}

/** The header that carries the policy in this mode, or null when the policy is off. */
export function cspHeaderName(mode: string): string | null {
  if (mode === 'off') return null
  if (mode === 'report-only') return 'content-security-policy-report-only'
  return 'content-security-policy'
}

/** A fresh nonce: 128 random bits. */
export function newNonce(): string {
  return randomBytes(16).toString('base64')
}

/**
 * Puts the nonce on every <script> opening tag of a chunk of the document that has none yet. Only for the chunks the
 * renderer builds from the head (unhead's tags), never for the app's markup, where a script would be someone's post.
 */
export function addNonce(html: string, nonce: string): string {
  return html.replace(/<script\b(?![^>]*\bnonce=)/g, `<script nonce="${nonce}"`)
}
