<script setup lang="ts">
// «Скрыто модерацией · N» above the comments, for those who moderate them (E15-04b, ADR-0225): what was deleted or hidden
// under the post, with the comment's text, the reason and «Вернуть». Folded until asked for. `lift` undoes a sanction,
// `false` when it failed; the page then reads the comments again and shows the one that came back.
import { ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { useToast } from '../../composables/useToast'
import type { CommentSanction } from '../../api/comment-moderation'
import { formatNumber, locale, t } from '../../i18n'

const props = defineProps<{
  sanctions: readonly CommentSanction[]
  lift: (sanction: CommentSanction) => Promise<boolean>
}>()

const toast = useToast()
const busy = ref<string | null>(null)
const dateFormat = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
})

const kindText = (sanction: CommentSanction) =>
  sanction.kind === 'comment_thread_hiding'
    ? t('comments.moderation.hideDone')
    : t('comments.moderation.deleteDone')

function reasonText(sanction: CommentSanction): string {
  const reason = t('notifications.reason', { reason: sanction.reasonTitle })
  return sanction.note ? `${reason} ${sanction.note}` : reason
}

async function giveBack(sanction: CommentSanction) {
  if (busy.value !== null) return
  busy.value = sanction.id
  try {
    if (await props.lift(sanction)) toast.show(t('comments.moderation.lifted'), { tone: 'success' })
    else toast.show(t('comments.moderation.liftFailed'), { tone: 'error' })
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <details v-if="sanctions.length > 0" class="sanctions" data-testid="comment-sanctions">
    <summary class="sanctions__summary">
      {{ t('comments.moderation.list', { count: formatNumber(sanctions.length) }) }}
    </summary>
    <ul class="sanctions__list">
      <li
        v-for="sanction in sanctions"
        :key="sanction.id"
        class="sanctions__item"
        data-testid="comment-sanction"
      >
        <p :id="`sanction-${sanction.id}`" class="sanctions__text" dir="auto">
          {{ sanction.text || t('comments.moderation.noText') }}
        </p>
        <p class="sanctions__muted">
          {{ kindText(sanction) }} ·
          <time :datetime="sanction.appliedAt">{{ dateFormat.format(new Date(sanction.appliedAt)) }}</time>
        </p>
        <p class="sanctions__muted">{{ reasonText(sanction) }}</p>
        <UiButton
          variant="secondary"
          :loading="busy === sanction.id"
          :aria-describedby="`sanction-${sanction.id}`"
          @click="giveBack(sanction)"
        >
          {{ t('comments.moderation.lift') }}
        </UiButton>
      </li>
    </ul>
  </details>
</template>

<style scoped>
.sanctions {
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.sanctions__summary {
  min-height: var(--size-touch);
  padding: var(--space-3);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  cursor: pointer;
}

.sanctions__list {
  margin: 0;
  padding: 0 var(--space-3);
  list-style: none;
}

.sanctions__item {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--space-2);
  padding: var(--space-3) 0;
  border-top: var(--size-border) solid var(--color-border);
}

.sanctions__text,
.sanctions__muted {
  margin: 0;
  max-width: 100%;
  overflow-wrap: anywhere;
}

.sanctions__text {
  white-space: pre-line;
}

.sanctions__muted {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
