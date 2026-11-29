import { describe, expect, it, vi } from 'vitest'
import type { ApiClient } from '../api/client'
import { defaultFeatureFlags, featureFlagsFrom, loadFeatureFlags } from '../api/feature-flags'
import { postMenuItems } from '../utils/post-menu'

// The flags of features (E01-14, ADR-0125): read from the API when a page loads; a failed call or a missing flag
// leaves the feature off. The load on a real page is in e2e/feature-flags.spec.ts.

const answer = (data: unknown) => ({ GET: vi.fn().mockResolvedValue({ data }) }) as unknown as ApiClient

describe('feature flags', () => {
  it('are all off by default', () => {
    expect(defaultFeatureFlags).toEqual({ postReport: false })
  })

  it('take the values the API gives', async () => {
    const client = answer({ flags: { postReport: true } })
    expect(await loadFeatureFlags(client)).toEqual({ postReport: true })
    expect(client.GET).toHaveBeenCalledWith('/api/v1/feature-flags')
  })

  it('stay off when the API fails, gives nothing or does not know a flag', async () => {
    const broken = { GET: vi.fn().mockRejectedValue(new Error('offline')) } as unknown as ApiClient
    expect(await loadFeatureFlags(broken)).toEqual(defaultFeatureFlags)
    expect(await loadFeatureFlags(answer(undefined))).toEqual(defaultFeatureFlags)
    expect(await loadFeatureFlags(answer({ flags: { postReport: false } }))).toEqual({
      postReport: false,
    })
  })

  it('ignore names the site does not read', () => {
    // A flag removed once its feature was built (postEdit, E07-16) is ignored like any unknown name.
    expect(featureFlagsFrom({ postEdit: true, somethingElse: true })).toEqual({
      postReport: false,
    })
  })

  it('set explicitly decide the items of the post menu', () => {
    const on = featureFlagsFrom({ postReport: true })
    expect(postMenuItems(false, on).map((item) => item.id)).toContain('report')
    expect(postMenuItems(false, defaultFeatureFlags).map((item) => item.id)).not.toContain('report')
  })
})
