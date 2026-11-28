// Loads the flags of features when a page loads (E01-14, ADR-0125): the site's server asks the API once per page and
// the state goes to the browser with the page. A flag switched by an operator shows on the next page load, without a
// deploy of the site or of the API. Runs after plugins/api.ts (plugins go in the order of their names).
import { loadFeatureFlags } from '~/api/feature-flags'

export default defineNuxtPlugin(async () => {
  useFeatureFlags().value = await loadFeatureFlags(useNuxtApp().$api)
})
