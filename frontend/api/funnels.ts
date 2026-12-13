// Product analytics (E17-09, ADR-0268): the steps of the sign-up and publishing funnels. The browser sends a step only
// with the «Аналитические» consent (composables/useFunnels.ts) to the site's own server
// (server/routes/bff/funnel-step.post.ts), which checks the consent cookie again and passes the step on to our API —
// without the person's session, so the step is tied to nothing but a random attempt id. No third-party tracker, no
// cookie; the steps end up in the project's own ClickHouse. A lost step is a step not counted, never an error.
import { parseConsent } from '../utils/cookie-consent'
import type { ApiClient } from './client'

/** The funnels and their steps in order, as the API takes them (ProductAnalytics/Funnels.cs). */
export const funnels = {
  signup: ['opened', 'code-sent', 'confirmed', 'onboarded'],
  publishing: ['editor-opened', 'draft-saved', 'published'],
} as const

export type Funnel = keyof typeof funnels
export type FunnelStepName<F extends Funnel = Funnel> = (typeof funnels)[F][number]

/** One step one attempt reached. */
export interface FunnelStep {
  funnel: Funnel
  step: FunnelStepName
  attempt: string
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** The step in `value` when it is one the API takes; `null` otherwise. */
export function parseFunnelStep(value: unknown): FunnelStep | null {
  if (typeof value !== 'object' || value === null) return null
  const { funnel, step, attempt } = value as Record<string, unknown>
  if (typeof funnel !== 'string' || !Object.hasOwn(funnels, funnel)) return null
  const steps: readonly string[] = funnels[funnel as Funnel]
  if (typeof step !== 'string' || !steps.includes(step)) return null
  if (typeof attempt !== 'string' || !uuid.test(attempt)) return null
  return { funnel: funnel as Funnel, step: step as FunnelStepName, attempt }
}

/** Whether the site's server may pass a step on: the `cookie_consent` value allows «Аналитические». */
export function allowsFunnelSteps(consentCookie: string | null | undefined): boolean {
  return parseConsent(consentCookie)?.analytics === true
}

/** Sends the step from the browser; a fetch with keepalive survives the page being left right after, as a beacon does. */
export function sendFunnelStep(step: FunnelStep): void {
  try {
    void fetch('/bff/funnel-step', {
      method: 'POST',
      body: JSON.stringify(step),
      headers: { 'content-type': 'application/json' },
      keepalive: true,
      credentials: 'same-origin',
    }).catch(() => {})
  } catch {
    // A step that cannot be sent is a step not counted, nothing more.
  }
}

/** Passes the step on to the API (on the site's server); whether it was kept, the API does not say. */
export async function forwardFunnelStep(client: ApiClient, step: FunnelStep): Promise<void> {
  await client.POST('/api/v1/analytics/funnel-steps', { body: step })
}
