// The bans of the signed-in person (E15-05, ADR-0171): asked in the browser after the page shows
// (server/routes/bff/restrictions.get.ts), so a page render never waits on it, and again when the person signs in or
// out. A guest and a failed read have none. A ban past its term is gone from the next answer: the API compares the term
// with its clock.
import { computed, watch } from 'vue'
import { generalRestriction, loadRestrictions, type AccountRestriction } from '../api/restrictions'

export const accountRestrictionsKey = 'account:restrictions'

export function useAccountRestrictions() {
  const account = useAccount()
  const { data, refresh } = useAsyncData<AccountRestriction[]>(
    accountRestrictionsKey,
    async () => (account.value.signedIn ? await loadRestrictions() : []),
    { server: false, lazy: true, default: () => [] },
  )
  watch(
    () => account.value.signedIn,
    () => refresh(),
  )
  const restrictions = computed(() => (account.value.signedIn ? (data.value ?? []) : []))
  /** The general ban: the person only reads, and the «Написать» buttons are closed. */
  const general = computed(() => generalRestriction(restrictions.value))
  return { restrictions, general, refresh }
}
