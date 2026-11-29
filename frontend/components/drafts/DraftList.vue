<script setup lang="ts">
// The section «Черновики» (E04-11, FR-PROFILE, ADR-0132): the person's own drafts, last edited first. A row opens the
// draft in the editor (/write?draft=<id>); «Удалить» asks first in a dialog and only then tells the page to delete.
// A post its author took off (E07-08, ADR-0155) is here again, marked «Снят с публикации».
// «Показать ещё» reads the next page. The states of docs/ui/README.md: skeletons while loading, a quiet text with
// «Написать» when there are no drafts, an error with «Повторить». The page (pages/drafts.vue) holds the state.
import { computed, ref } from 'vue'
import { Trash2 } from 'lucide-vue-next'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { draftEditorPath, type DraftCard } from '../../api/drafts'
import { writePath } from '../../utils/navigation'
import { locale, t } from '../../i18n'

export type DraftListState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; cards: DraftCard[]; hasMore: boolean }

withDefaults(
  defineProps<{
    state: DraftListState
    loadingMore?: boolean
    moreFailed?: boolean
    /** The draft being deleted: its button waits. */
    deleting?: string | null
  }>(),
  { loadingMore: false, moreFailed: false, deleting: null },
)
const emit = defineEmits<{ retry: []; more: []; delete: [id: string] }>()

// A fixed time zone keeps the server and the browser on the same text, so hydration does not differ.
const dateFormat = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'long',
  hour: '2-digit',
  minute: '2-digit',
  timeZone: 'UTC',
})
const editedAt = (card: DraftCard) =>
  t('ownDrafts.edited', { date: dateFormat.format(new Date(card.updatedAt)) })
const titleOf = (card: DraftCard) => card.title?.trim() || t('ownDrafts.untitled')

/** The draft the confirmation dialog asks about. */
const asking = ref<DraftCard | null>(null)
const confirmOpen = computed({
  get: () => asking.value !== null,
  set: (open: boolean) => {
    if (!open) asking.value = null
  },
})

function confirmDelete() {
  const card = asking.value
  asking.value = null
  if (card) emit('delete', card.id)
}
</script>

<template>
  <div class="drafts" data-testid="drafts-list">
    <div v-if="state.status === 'loading'" class="drafts__card" aria-busy="true" data-testid="drafts-loading">
      <span class="visually-hidden" role="status">{{ t('ownDrafts.loading') }}</span>
      <div v-for="row in 4" :key="row" class="drafts__row">
        <span class="drafts__text"><UiSkeleton width="60%" /><UiSkeleton width="90%" /></span>
      </div>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('ownDrafts.failed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" data-testid="drafts-retry" @click="emit('retry')">{{
          t('common.retry')
        }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="state.cards.length === 0" data-testid="drafts-empty">
      {{ t('ownDrafts.empty') }}
      <template #actions>
        <NuxtLink :to="writePath" class="drafts__write" data-testid="drafts-write">{{
          t('ownDrafts.write')
        }}</NuxtLink>
      </template>
    </UiState>

    <template v-else>
      <ul class="drafts__card drafts__items" :aria-label="t('ownDrafts.list')">
        <li v-for="card in state.cards" :key="card.id" class="drafts__row" data-testid="draft">
          <NuxtLink :to="draftEditorPath(card.id)" class="drafts__link" data-testid="draft-open">
            <span class="drafts__text">
              <span class="drafts__title" data-testid="draft-title">{{ titleOf(card) }}</span>
              <span class="drafts__excerpt" data-testid="draft-excerpt">{{
                card.excerpt || t('ownDrafts.noText')
              }}</span>
              <span v-if="card.publishedAt" class="drafts__mark" data-testid="draft-unpublished">{{
                t('ownDrafts.unpublished')
              }}</span>
              <time class="drafts__muted" :datetime="card.updatedAt" data-testid="draft-edited">{{
                editedAt(card)
              }}</time>
            </span>
          </NuxtLink>
          <UiButton
            variant="ghost"
            size="sm"
            :loading="deleting === card.id"
            :aria-label="t('ownDrafts.deleteNamed', { title: titleOf(card) })"
            data-testid="draft-delete"
            @click="asking = card"
          >
            <Trash2 class="drafts__icon" aria-hidden="true" />
          </UiButton>
        </li>
      </ul>
      <p v-if="moreFailed" class="drafts__muted" role="alert">{{ t('ownDrafts.moreFailed') }}</p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        :loading="loadingMore"
        data-testid="drafts-more"
        @click="emit('more')"
        >{{ moreFailed ? t('common.retry') : t('ownDrafts.more') }}</UiButton
      >
    </template>

    <UiModal v-model:open="confirmOpen" :title="t('ownDrafts.deleteConfirm')">
      <p class="drafts__muted">{{ t('ownDrafts.deleteConfirmText') }}</p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="confirmOpen = false">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton variant="danger" data-testid="draft-delete-confirm" @click="confirmDelete">{{
          t('actions.delete')
        }}</UiButton>
      </template>
    </UiModal>
  </div>
</template>

<style scoped>
.drafts {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.drafts__card {
  padding: var(--space-2) var(--space-4);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.drafts__items {
  display: flex;
  flex-direction: column;
  margin: 0;
  list-style: none;
}

.drafts__row {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  min-height: var(--size-touch);
  padding: var(--space-3) 0;
}

.drafts__row + .drafts__row {
  border-top: var(--size-border) solid var(--color-border);
}

.drafts__link {
  display: flex;
  flex: 1;
  min-width: 0;
  color: inherit;
  text-decoration: none;
}

.drafts__text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.drafts__title {
  overflow: hidden;
  font-weight: var(--font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.drafts__excerpt {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  line-clamp: 2;
  overflow-wrap: anywhere;
}

.drafts__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* A post its author took off (E07-08, ADR-0155): the mark stands out from the date under it. */
.drafts__mark {
  color: var(--color-text);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.drafts__write {
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  color: var(--color-accent);
  font-weight: var(--font-weight-medium);
}

.drafts__icon {
  width: var(--space-5);
  height: var(--space-5);
}
</style>
