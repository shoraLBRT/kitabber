// The flags of features for the page (E01-14, ADR-0125): filled once per page load by plugins/feature-flags.ts and
// handed to the browser with the page, so the first paint and the hydrated page show the same items.
import { defaultFeatureFlags, type FeatureFlags } from '../api/feature-flags'

export function useFeatureFlags() {
  return useState<FeatureFlags>('feature-flags', () => ({ ...defaultFeatureFlags }))
}
