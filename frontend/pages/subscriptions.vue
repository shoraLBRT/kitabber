<script setup lang="ts">
// The section «Подписки» (E11-05, FR-SUB, FR-PROFILE, ADR-0130) at `/subscriptions`: the person's own blogs and topics,
// the newest subscriptions first, searched by name or address and narrowed to blogs or topics, and «Отписаться» from
// every chosen one in one action. Only the person sees it: the list is read in the browser through
// /bff/own-subscriptions with their token (ADR-0018), and a guest is asked to sign in. The search waits for a pause in
// typing; an unsubscribe drops the rows that went and keeps the rest, so the next page's cursor still holds.
import { computed, onBeforeUnmount, ref, shallowRef, watch } from 'vue'
import OwnSubscriptionList, {
  type OwnSubscriptionListState,
} from '~/components/subscriptions/OwnSubscriptionList.vue'
import UiButton from '~/components/ui/UiButton.vue'
import UiState from '~/components/ui/UiState.vue'
import {
  bulkUnsubscribeMax,
  ownSubscriptionQuery,
  withoutCards,
  type BulkUnsubscribeOutcome,
  type OwnSubscriptionKind,
} from '~/api/own-subscriptions'
import {
  appendSubscriptionCards,
  type SubscriptionCard,
  type SubscriptionListPage,
} from '~/api/subscriptions'
import { t } from '../i18n'

/** How long the search waits after the last key, in milliseconds. */
const searchPause = 300

useHead({ title: t('nav.subscriptions') })

const account = useAccount()
const authWindow = useAuthWindow()
const toast = useToast()

const search = ref('')
const searched = ref('')
const kind = ref<OwnSubscriptionKind>('all')
const selected = ref<string[]>([])

let timer: ReturnType<typeof setTimeout> | undefined
watch(search, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => {
    searched.value = value.trim()
  }, searchPause)
})
onBeforeUnmount(() => clearTimeout(timer))

const read = (cursor?: string | null) =>
  $fetch<SubscriptionListPage>('/bff/own-subscriptions', {
    query: ownSubscriptionQuery(searched.value, kind.value, cursor),
  })

const shown = shallowRef<SubscriptionCard[] | null>(null)
const nextCursor = ref<string | null>(null)
const loadingMore = ref(false)
const moreFailed = ref(false)
const unsubscribing = ref(false)

const { status, refresh } = useAsyncData(
  'own-subscriptions',
  async () => {
    if (!account.value.signedIn) return null
    const page = await read()
    shown.value = page.items
    nextCursor.value = page.nextCursor ?? null
    moreFailed.value = false
    selected.value = []
    return page
  },
  { server: false, lazy: true, default: () => null, watch: [searched, kind, () => account.value.signedIn] },
)

const state = computed<OwnSubscriptionListState>(() => {
  if (status.value === 'error') return { status: 'error' }
  if (status.value !== 'success' || !shown.value) return { status: 'loading' }
  return { status: 'found', cards: shown.value, hasMore: nextCursor.value !== null }
})

async function loadMore() {
  const cursor = nextCursor.value
  if (!cursor || !shown.value || loadingMore.value) return
  loadingMore.value = true
  moreFailed.value = false
  try {
    const page = await read(cursor)
    // A new search started meanwhile: its first page replaces these.
    if (cursor !== nextCursor.value) return
    shown.value = appendSubscriptionCards(shown.value, page)
    nextCursor.value = page.nextCursor ?? null
  } catch {
    moreFailed.value = true
  } finally {
    loadingMore.value = false
  }
}

// One action for the person; the API takes 100 at a time, so a longer choice goes in parts.
async function unsubscribe() {
  const chosen = [...selected.value]
  if (chosen.length === 0 || unsubscribing.value) return
  unsubscribing.value = true
  let gone = 0
  let outcome: BulkUnsubscribeOutcome = { status: 'done', unsubscribed: 0 }
  const done: string[] = []
  for (let from = 0; from < chosen.length && outcome.status === 'done'; from += bulkUnsubscribeMax) {
    const part = chosen.slice(from, from + bulkUnsubscribeMax)
    outcome = await $fetch<BulkUnsubscribeOutcome>('/bff/unsubscribe-many', {
      method: 'POST',
      body: { blogIds: part },
    }).catch((): BulkUnsubscribeOutcome => ({ status: 'error' }))
    if (outcome.status === 'done') {
      gone += outcome.unsubscribed
      done.push(...part)
    }
  }
  unsubscribing.value = false
  if (shown.value) shown.value = withoutCards(shown.value, done)
  selected.value = selected.value.filter((id) => !done.includes(id))
  if (outcome.status === 'done') {
    toast.show(t('ownSubscriptions.done', { count: gone }))
    return
  }
  toast.show(
    outcome.status === 'unauthorized'
      ? t('ownSubscriptions.signedOut')
      : t('ownSubscriptions.failedUnsubscribe'),
    { tone: 'error' },
  )
}

function signIn() {
  authWindow.value = { open: true, mode: 'sign-in' }
}
</script>

<template>
  <section class="subscriptions" aria-labelledby="subscriptions-title" data-testid="subscriptions">
    <h1 id="subscriptions-title" class="subscriptions__title">{{ t('nav.subscriptions') }}</h1>
    <OwnSubscriptionList
      v-if="account.signedIn"
      v-model:search="search"
      v-model:kind="kind"
      v-model:selected="selected"
      :state="state"
      :searched="searched"
      :loading-more="loadingMore"
      :more-failed="moreFailed"
      :unsubscribing="unsubscribing"
      @retry="refresh()"
      @more="loadMore()"
      @unsubscribe="unsubscribe()"
    />
    <UiState v-else data-testid="subscriptions-guest">
      {{ t('ownSubscriptions.guest') }}
      <template #actions>
        <UiButton @click="signIn()">{{ t('common.signIn') }}</UiButton>
      </template>
    </UiState>
  </section>
</template>

<style scoped>
.subscriptions {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.subscriptions__title {
  margin: 0;
  padding: 0 var(--space-5);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}
</style>
