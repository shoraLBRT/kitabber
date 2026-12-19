// The order of «Моя лента» (E08-04a, FR-FEED, ADR-0089): by date or by hotness, a setting of the account. The site's
// server reads it before it renders the feed, so the first page comes already in the chosen order on every device; a new
// choice is saved to the account (a failed save keeps the order for this visit and says so). Only a signed-in person has
// the feed, so there is no guest's choice.
import { accountMyFeedSort, ownPreferences, type Preferences } from '~/api/preferences'
import type { MyFeedSort } from '~/api/feeds'
import { useToast } from './useToast'
import { t } from '../i18n'

export async function useMyFeedSort() {
  const sort = useState<MyFeedSort>('my-feed:sort', () => 'date')
  // Once the saved order is read, later visits in this tab keep the one in use.
  const known = useState('my-feed:sort-known', () => false)
  const { $api } = useNuxtApp()

  if (!known.value) {
    const saved = import.meta.server
      ? await ownPreferences($api)
      : await $fetch<Preferences>('/bff/preferences').catch(() => null)
    sort.value = accountMyFeedSort(saved)
    known.value = true
  }

  async function choose(next: MyFeedSort): Promise<void> {
    sort.value = next
    const saved = await $fetch('/bff/preferences/feeds/my', { method: 'PUT', body: { sort: next } }).then(
      () => true,
      () => false,
    )
    if (!saved) useToast().show(t('feed.mySortNotSaved'), { tone: 'error' })
  }

  return { sort: readonly(sort), choose }
}
