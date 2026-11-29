<script setup lang="ts">
// The list of those who reacted (E10-04, FR-REACT, docs/ui/post.md, ADR-0129): rows of people by their personal blogs,
// the newest reactions first, each leading to the blog and with the picture of the reaction put. «Показать ещё» reads
// the next page. The states of docs/ui/README.md: skeletons while loading, a quiet text when the list is empty, an error
// with «Повторить». The dialog around it (ReactorListDialog.vue) holds the state.
import ReactionIcon from './ReactionIcon.vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { blogPath, blogTitle } from '../../api/profiles'
import type { ReactorCard } from '../../api/reactions'
import { reactionGraphic } from '../../utils/reaction-graphics'
import { t } from '../../i18n'

export type ReactorListState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; cards: ReactorCard[]; hasMore: boolean }

withDefaults(defineProps<{ state: ReactorListState; loadingMore?: boolean; moreFailed?: boolean }>(), {
  loadingMore: false,
  moreFailed: false,
})
const emit = defineEmits<{ retry: []; more: []; leave: [] }>()

const blogOf = (card: ReactorCard) => ({ id: card.blogId, nickname: card.nickname })
</script>

<template>
  <div class="reactor-list" data-testid="reactor-list">
    <div v-if="state.status === 'loading'" aria-busy="true" data-testid="reactor-list-loading">
      <span class="visually-hidden" role="status">{{ t('reactors.loading') }}</span>
      <div v-for="row in 4" :key="row" class="reactor-list__row">
        <UiSkeleton shape="avatar" size="md" />
        <span class="reactor-list__text"><UiSkeleton width="50%" /></span>
      </div>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('reactors.failed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" data-testid="reactor-list-retry" @click="emit('retry')">{{
          t('common.retry')
        }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="state.cards.length === 0">{{ t('reactors.empty') }}</UiState>

    <template v-else>
      <ul class="reactor-list__items" :aria-label="t('reactors.title')">
        <li
          v-for="card in state.cards"
          :key="card.blogId"
          class="reactor-list__row"
          data-testid="reactor-card"
        >
          <NuxtLink :to="blogPath(blogOf(card))" class="reactor-list__link" @click="emit('leave')">
            <UiAvatar :name="blogTitle(card)" :sources="card.avatarSources" size="md" decorative />
            <span class="reactor-list__text">
              <span class="reactor-list__name" data-testid="reactor-card-name">{{ blogTitle(card) }}</span>
            </span>
          </NuxtLink>
          <span
            v-if="reactionGraphic(card.kind)"
            class="reactor-list__kind"
            :data-kind="card.kind"
            data-testid="reactor-card-kind"
          >
            <ReactionIcon :code="card.kind" size="md" />
          </span>
        </li>
      </ul>
      <p v-if="moreFailed" class="reactor-list__more-failed" role="alert">{{ t('reactors.moreFailed') }}</p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        :loading="loadingMore"
        data-testid="reactor-list-more"
        @click="emit('more')"
        >{{ moreFailed ? t('common.retry') : t('reactors.more') }}</UiButton
      >
    </template>
  </div>
</template>

<style scoped>
.reactor-list {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.reactor-list__items {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.reactor-list__row {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  padding: var(--space-2) 0;
}

.reactor-list__link {
  display: flex;
  flex: 1;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  color: inherit;
  text-decoration: none;
}

.reactor-list__text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
}

.reactor-list__name {
  overflow: hidden;
  font-weight: var(--font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.reactor-list__kind {
  display: inline-flex;
  flex: none;
}

.reactor-list__more-failed {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
