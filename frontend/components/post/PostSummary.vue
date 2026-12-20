<script setup lang="ts">
// The automatic summary of a long post (E17-11, ADR-0271), above its text: «Краткое содержание», the text and the mark
// «Краткое содержание создано автоматически», so a reader never takes it for the author's words. Read in the browser once
// the page shows, so a page render never waits on it. A reader sees only a written summary — nothing while it is read,
// is missing or the post is short — and a quiet failure with «Повторить». Its author also sees that it is being
// written, that it failed and that it is off, and turns it off («Скрыть», hidden at once) or on («Показать»).
import { computed, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import {
  postSummaryApi,
  summaryShown,
  type PostSummaryApi,
  type PostSummaryState,
} from '../../api/post-summary'
import { t } from '../../i18n'

const props = defineProps<{
  postId: string
  /** The calls; the site's server makes them by default. */
  api?: PostSummaryApi
  /** The state as given, for the component tests; the block reads it itself otherwise. */
  shownState?: PostSummaryState
}>()

const calls = props.api ?? postSummaryApi()
const read = ref<PostSummaryState>({ status: 'loading' })
const state = computed(() => props.shownState ?? read.value)
const switching = ref(false)
const switchFailed = ref(false)

async function load() {
  read.value = { status: 'loading' }
  const summary = await calls.load(props.postId)
  read.value = summary ? { status: 'found', summary } : { status: 'error' }
}

async function toggle(enabled: boolean) {
  switching.value = true
  switchFailed.value = false
  const summary = await calls.switch(props.postId, enabled)
  switching.value = false
  if (summary) read.value = { status: 'found', summary }
  else switchFailed.value = true
}

onMounted(() => {
  if (!props.shownState) void load()
})

const found = computed(() => (state.value.status === 'found' ? state.value.summary : null))
</script>

<template>
  <div
    v-if="state.status === 'loading'"
    class="summary__loading"
    aria-busy="true"
    data-testid="post-summary-loading"
  >
    <span class="visually-hidden" role="status">{{ t('summary.loading') }}</span>
  </div>

  <p
    v-else-if="state.status === 'error'"
    class="summary__status summary__muted"
    data-testid="post-summary-error"
  >
    {{ t('summary.loadFailed') }}
    <UiButton variant="ghost" size="sm" @click="load()">{{ t('common.retry') }}</UiButton>
  </p>

  <section
    v-else-if="found && summaryShown(found)"
    class="summary"
    aria-labelledby="post-summary-title"
    :data-state="found.state"
    data-testid="post-summary"
  >
    <h2 id="post-summary-title" class="summary__title">{{ t('summary.title') }}</h2>
    <p v-if="found.state === 'ready'" class="summary__text" dir="auto" data-testid="post-summary-text">
      {{ found.text }}
    </p>
    <p v-else-if="found.state === 'pending'" class="summary__muted" data-testid="post-summary-pending">
      {{ t('summary.pending') }}
    </p>
    <p v-else-if="found.state === 'failed'" class="summary__muted" data-testid="post-summary-failed">
      {{ t('summary.failed') }}
    </p>
    <p v-else-if="found.state === 'off'" class="summary__muted" data-testid="post-summary-off">
      {{ t('summary.off') }}
    </p>
    <footer class="summary__footer">
      <p v-if="found.state !== 'off'" class="summary__mark" data-testid="post-summary-mark">
        {{ t('summary.automatic') }}
      </p>
      <UiButton
        v-if="found.manageable"
        variant="ghost"
        size="sm"
        :busy="switching"
        :disabled="switching"
        data-testid="post-summary-switch"
        @click="toggle(!found.enabled)"
      >
        {{ found.enabled ? t('summary.hide') : t('summary.show') }}
      </UiButton>
    </footer>
    <p v-if="switchFailed" class="summary__muted" role="alert" data-testid="post-summary-switch-failed">
      {{ t('summary.switchFailed') }}
    </p>
  </section>
</template>

<style scoped>
.summary {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0 0 var(--space-4);
  padding: var(--space-3) var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.summary__title {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.summary__text {
  margin: 0;
  line-height: var(--line-height-normal);
  overflow-wrap: anywhere;
}

.summary__footer {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  align-items: center;
  justify-content: space-between;
}

.summary__mark,
.summary__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* Out of the flow: in it, the empty status would keep a gap of the post's column, and the text would jump up when
  there is nothing to show, as in most posts (#735). */
.summary__loading {
  position: absolute;
}

.summary__status {
  margin: 0 0 var(--space-2);
}
</style>
