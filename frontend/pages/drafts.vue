<script setup lang="ts">
// The section «Черновики» (E04-11, FR-PROFILE, ADR-0132) at `/drafts`: the person's own drafts, last edited first,
// each opening in the editor. Only the author sees them: the list is read in the browser through /bff/own-drafts with
// their token (ADR-0018), and a guest is asked to sign in. A draft is deleted only after the dialog of DraftList asks
// (DELETE /bff/post, as a post's own menu does); its row goes, and so do the copies the editors kept of it in this
// browser (`posts.draft.<id>:*`, ADR-0131), so no editor brings its text back as a new draft.
import { computed, ref, shallowRef } from 'vue'
import DraftList, { type DraftListState } from '~/components/drafts/DraftList.vue'
import UiButton from '~/components/ui/UiButton.vue'
import UiState from '~/components/ui/UiState.vue'
import { appendDraftCards, type DraftCard, type DraftListPage } from '~/api/drafts'
import { forgetAllPostDrafts } from '~/utils/post-draft'
import { t } from '../i18n'

useHead({ title: t('nav.drafts') })

const account = useAccount()
const authWindow = useAuthWindow()
const toast = useToast()

const read = (cursor?: string | null) =>
  $fetch<DraftListPage>('/bff/own-drafts', { query: cursor ? { cursor } : {} })

const shown = shallowRef<DraftCard[] | null>(null)
const nextCursor = ref<string | null>(null)
const loadingMore = ref(false)
const moreFailed = ref(false)
const deleting = ref<string | null>(null)

const { status, refresh } = useAsyncData(
  'own-drafts',
  async () => {
    if (!account.value.signedIn) return null
    const page = await read()
    shown.value = page.items
    nextCursor.value = page.nextCursor ?? null
    moreFailed.value = false
    return page
  },
  { server: false, lazy: true, default: () => null, watch: [() => account.value.signedIn] },
)

const state = computed<DraftListState>(() => {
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
    shown.value = appendDraftCards(shown.value, page)
    nextCursor.value = page.nextCursor ?? null
  } catch {
    moreFailed.value = true
  } finally {
    loadingMore.value = false
  }
}

async function remove(id: string) {
  if (deleting.value) return
  deleting.value = id
  const status = await $fetch('/bff/post', { method: 'DELETE', query: { id } }).then(
    () => 204,
    (error: { statusCode?: number }) => error?.statusCode ?? 0,
  )
  deleting.value = null
  // A draft already gone (deleted in another tab, or published) leaves the list as well.
  if (status === 204 || status === 404) {
    forgetAllPostDrafts(globalThis.localStorage, id)
    if (shown.value) shown.value = shown.value.filter((card) => card.id !== id)
    toast.show(t('ownDrafts.deleted'), { tone: 'success' })
    return
  }
  toast.show(status === 401 ? t('ownDrafts.signedOut') : t('ownDrafts.deleteFailed'), { tone: 'error' })
}

function signIn() {
  authWindow.value = { open: true, mode: 'sign-in' }
}
</script>

<template>
  <section class="drafts-page" aria-labelledby="drafts-title" data-testid="drafts">
    <h1 id="drafts-title" class="drafts-page__title">{{ t('nav.drafts') }}</h1>
    <DraftList
      v-if="account.signedIn"
      :state="state"
      :loading-more="loadingMore"
      :more-failed="moreFailed"
      :deleting="deleting"
      @retry="refresh()"
      @more="loadMore()"
      @delete="remove"
    />
    <UiState v-else data-testid="drafts-guest">
      {{ t('ownDrafts.guest') }}
      <template #actions>
        <UiButton @click="signIn()">{{ t('common.signIn') }}</UiButton>
      </template>
    </UiState>
  </section>
</template>

<style scoped>
.drafts-page {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.drafts-page__title {
  margin: 0;
  padding: 0 var(--space-5);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}
</style>
