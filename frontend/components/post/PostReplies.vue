<script setup lang="ts">
// The replies to a published post on its page (E07-10, FR-POST, docs/ui/post.md, ADR-0163): «Ответы (N)» under the
// comments, each reply the card of an embedded post (EmbeddedPostCard, ADR-0160), newest first, and «Ответить
// постом», which opens the editor with the post as the reply's target. States: loading (a skeleton), a failure with
// «Повторить», «Ответов пока нет», and «Показать ещё» while more pages are left. The list is read once the section
// comes within a screen of the view (`start` of useReplies), so a long comment tree is drawn first.
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import EmbeddedPostCard from './EmbeddedPostCard.vue'
import UiButton from '../ui/UiButton.vue'
import UiState from '../ui/UiState.vue'
import { replyEditorPath } from '../../api/replies'
import { useReplies, type RepliesState } from '../../composables/useReplies'
import { t } from '../../i18n'

const props = defineProps<{
  postId: string
  /** The list as given, for the component tests; the section reads it itself otherwise. */
  shownState?: RepliesState
}>()

const replies = useReplies(() => props.postId)
const { state: readState, loadingMore, moreFailed } = replies
const state = computed(() => props.shownState ?? readState.value)

const root = ref<HTMLElement | null>(null)
let observer: IntersectionObserver | null = null

onMounted(() => {
  if (props.shownState) return
  if (typeof IntersectionObserver === 'undefined' || !root.value) {
    replies.start()
    return
  }
  observer = new IntersectionObserver(
    (entries) => {
      if (!entries.some((entry) => entry.isIntersecting)) return
      observer?.disconnect()
      replies.start()
    },
    { rootMargin: '100% 0px' },
  )
  observer.observe(root.value)
})

onBeforeUnmount(() => observer?.disconnect())

function reply() {
  void navigateTo(replyEditorPath(props.postId))
}
</script>

<template>
  <section ref="root" class="replies" aria-labelledby="replies-title" data-testid="replies">
    <header class="replies__header">
      <h2 id="replies-title" class="replies__title" data-testid="replies-title">
        {{ state.status === 'found' ? t('replies.titleCount', { count: state.total }) : t('replies.title') }}
      </h2>
      <UiButton variant="secondary" size="sm" data-testid="reply-open" @click="reply">
        {{ t('replies.write') }}
      </UiButton>
    </header>

    <div v-if="state.status === 'loading'" aria-busy="true" data-testid="replies-loading">
      <span class="visually-hidden" role="status">{{ t('replies.loading') }}</span>
      <!-- As high as the empty text at any width: most posts have none, and what is below then stays put (#735). -->
      <p class="replies__muted replies__skeleton" aria-hidden="true">
        <span>{{ t('replies.empty') }}</span>
      </p>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error" data-testid="replies-error">
      {{ t('replies.loadFailed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" @click="replies.retry()">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>

    <p v-else-if="state.status === 'empty'" class="replies__muted" data-testid="replies-empty">
      {{ t('replies.empty') }}
    </p>

    <template v-else>
      <ul class="replies__list">
        <li v-for="card in state.replies" :key="card.id" data-testid="reply-item">
          <EmbeddedPostCard :card="card" />
        </li>
      </ul>
      <p v-if="moreFailed" class="replies__error" role="alert">{{ t('replies.moreFailed') }}</p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        size="sm"
        :loading="loadingMore"
        data-testid="replies-more"
        @click="replies.loadMore()"
      >
        {{ t('replies.more') }}
      </UiButton>
    </template>
  </section>
</template>

<style scoped>
.replies {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.replies__header {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.replies__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.replies__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  margin: 0;
  padding: 0;
  list-style: none;
}

.replies__muted {
  margin: 0;
  color: var(--color-muted);
}

.replies__error {
  margin: 0;
  color: var(--color-danger);
}

.replies__skeleton {
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.replies__skeleton > span {
  visibility: hidden;
}
</style>
