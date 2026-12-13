// The steps of the sign-up and publishing funnels the browser reports (E17-09, ADR-0268). Only with the «Аналитические»
// consent (ADR-0066): without it nothing is sent and nothing is kept, and a withdrawal forgets the attempts at the next
// step. An attempt is a random id kept in this tab's sessionStorage from the funnel's first step to its last, so the
// steps of one attempt are counted together; it is not a cookie, is never tied to the account and dies with the tab.
// Steps go to the site's own server (server/routes/bff/funnel-step.post.ts) and from there to our API and ClickHouse —
// never to anyone else. The first step of a funnel comes as a page opens, so it waits for an idle moment and adds
// nothing to the start-up (ADR-0264); the others come from a click and go at once with keepalive, which survives the
// page being left right after.
import { funnels, sendFunnelStep, type Funnel, type FunnelStep, type FunnelStepName } from '../api/funnels'
import { hasCookieConsent, loadCookieConsent } from './useCookieConsent'

const storageKey = (funnel: Funnel) => `funnel-attempt:${funnel}`

// The steps already sent in this page's life: an autosave every few seconds reports its step once.
const sent = new Set<string>()

function storage(): Storage | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage
  } catch {
    return null
  }
}

/** Forgets the attempts of every funnel in this tab. */
export function forgetFunnelAttempts(): void {
  sent.clear()
  const store = storage()
  for (const funnel of Object.keys(funnels) as Funnel[]) store?.removeItem(storageKey(funnel))
}

function attemptFor(funnel: Funnel, first: boolean): string {
  const store = storage()
  const kept = first ? null : store?.getItem(storageKey(funnel))
  if (kept) return kept
  const made = crypto.randomUUID()
  store?.setItem(storageKey(funnel), made)
  return made
}

function whenIdle(run: () => void): void {
  if (typeof requestIdleCallback === 'function') requestIdleCallback(run, { timeout: 5000 })
  else setTimeout(run, 0)
}

/** Reports that this tab's attempt at `funnel` reached `step`; nothing happens without the analytics consent. */
export function trackFunnelStep<F extends Funnel>(funnel: F, step: FunnelStepName<F>): void {
  if (typeof window === 'undefined') return
  loadCookieConsent()
  if (!hasCookieConsent('analytics')) {
    forgetFunnelAttempts()
    return
  }
  const steps: readonly string[] = funnels[funnel]
  const first = steps[0] === step
  const attempt = attemptFor(funnel, first)
  if (steps.at(-1) === step) storage()?.removeItem(storageKey(funnel))
  if (sent.has(`${attempt}:${step}`)) return
  sent.add(`${attempt}:${step}`)
  const body = { funnel, step, attempt } as FunnelStep
  // Waiting, it asks again: a consent withdrawn meanwhile stops it.
  if (first) whenIdle(() => hasCookieConsent('analytics') && sendFunnelStep(body))
  else sendFunnelStep(body)
}
