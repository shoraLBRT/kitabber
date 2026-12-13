import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { allowsFunnelSteps, parseFunnelStep, type FunnelStep } from '../../api/funnels'
import { resetCookieConsentForTests, setCookieConsent } from '../../composables/useCookieConsent'
import { forgetFunnelAttempts, trackFunnelStep } from '../../composables/useFunnels'
import { acceptAll, necessaryOnly, serializeConsent } from '../../utils/cookie-consent'

// Product analytics (E17-09, ADR-0268): which steps the site's server takes and passes on, and what the browser sends —
// nothing without the «Аналитические» consent, only to the site's own server, the steps of one attempt under one random
// id. Counting the funnels is the API's (FunnelRulesTests, FunnelApiTests); both profiles: e2e/funnels.spec.ts.
const attempt = '0195f3a0-0000-4000-8000-000000000001'

let calls: { url: string; body: FunnelStep }[] = []

beforeEach(() => {
  vi.useFakeTimers()
  calls = []
  sessionStorage.clear()
  forgetFunnelAttempts()
  resetCookieConsentForTests()
  vi.stubGlobal(
    'fetch',
    vi.fn((url: string, init: RequestInit) => {
      calls.push({ url, body: JSON.parse(init.body as string) as FunnelStep })
      return Promise.resolve(new Response(null, { status: 204 }))
    }),
  )
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.useRealTimers()
  setCookieConsent(necessaryOnly)
})

describe('parseFunnelStep', () => {
  it('takes a step of a known funnel with a random attempt id', () => {
    expect(parseFunnelStep({ funnel: 'signup', step: 'code-sent', attempt })).toEqual({
      funnel: 'signup',
      step: 'code-sent',
      attempt,
    })
    expect(parseFunnelStep({ funnel: 'publishing', step: 'published', attempt, account: 'x' })).toEqual({
      funnel: 'publishing',
      step: 'published',
      attempt,
    })
  })

  it('refuses an unknown funnel, a step of another funnel and a missing or malformed attempt', () => {
    expect(parseFunnelStep({ funnel: 'checkout', step: 'opened', attempt })).toBeNull()
    expect(parseFunnelStep({ funnel: 'toString', step: 'opened', attempt })).toBeNull()
    expect(parseFunnelStep({ funnel: 'signup', step: 'published', attempt })).toBeNull()
    expect(parseFunnelStep({ funnel: 'signup', step: 'opened' })).toBeNull()
    expect(parseFunnelStep({ funnel: 'signup', step: 'opened', attempt: 'me@example.com' })).toBeNull()
    expect(parseFunnelStep(null)).toBeNull()
  })
})

describe('allowsFunnelSteps', () => {
  it('passes steps on only when the consent cookie allows analytics', () => {
    expect(allowsFunnelSteps(serializeConsent(acceptAll))).toBe(true)
    expect(allowsFunnelSteps(serializeConsent(necessaryOnly))).toBe(false)
    expect(allowsFunnelSteps(undefined)).toBe(false)
    expect(allowsFunnelSteps('v0.analytics-1')).toBe(false)
  })
})

describe('trackFunnelStep', () => {
  it('sends nothing and keeps nothing without a choice or after «Только необходимые»', () => {
    trackFunnelStep('signup', 'opened')
    setCookieConsent(necessaryOnly)
    trackFunnelStep('signup', 'code-sent')
    trackFunnelStep('publishing', 'published')
    vi.runAllTimers()

    expect(calls).toEqual([])
    expect(sessionStorage.length).toBe(0)
  })

  it('with consent sends the steps of one attempt under one id to the site’s own server', () => {
    setCookieConsent(acceptAll)
    trackFunnelStep('signup', 'opened')
    // The first step waits for an idle moment: it comes as the page opens.
    expect(calls).toEqual([])
    vi.runAllTimers()
    trackFunnelStep('signup', 'code-sent')
    trackFunnelStep('signup', 'confirmed')
    trackFunnelStep('signup', 'onboarded')

    expect(calls.map((c) => c.url)).toEqual(Array(4).fill('/bff/funnel-step'))
    expect(calls.map((c) => c.body.step)).toEqual(['opened', 'code-sent', 'confirmed', 'onboarded'])
    expect(new Set(calls.map((c) => c.body.attempt)).size).toBe(1)
    expect(calls[0]!.body.attempt).toMatch(/^[0-9a-f-]{36}$/)
    // The last step ends the attempt: the next sign-up is a new one.
    expect(sessionStorage.getItem('funnel-attempt:signup')).toBeNull()
  })

  it('sends a repeated step once and starts a new attempt when the funnel starts again', () => {
    setCookieConsent(acceptAll)
    trackFunnelStep('publishing', 'editor-opened')
    trackFunnelStep('publishing', 'draft-saved')
    trackFunnelStep('publishing', 'draft-saved')
    trackFunnelStep('publishing', 'editor-opened')
    vi.runAllTimers()

    expect(calls.map((c) => c.body.step)).toEqual(['draft-saved', 'editor-opened', 'editor-opened'])
    const [saved, first, second] = calls.map((c) => c.body.attempt)
    expect(first).toBe(saved)
    expect(second).not.toBe(first)
  })

  it('forgets the attempts once the consent is withdrawn', () => {
    setCookieConsent(acceptAll)
    trackFunnelStep('signup', 'opened')
    expect(sessionStorage.getItem('funnel-attempt:signup')).not.toBeNull()

    setCookieConsent(necessaryOnly)
    trackFunnelStep('signup', 'code-sent')
    vi.runAllTimers()

    expect(sessionStorage.getItem('funnel-attempt:signup')).toBeNull()
    // Even the first step, still waiting for an idle moment, is not sent.
    expect(calls).toEqual([])
  })
})
