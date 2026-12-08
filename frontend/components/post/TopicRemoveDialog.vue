<script setup lang="ts">
// «Убрать из темы» (E11-09, FR-TOPIC, ADR-0186): a topic moderator removes a post from the topic with a reason from the
// moderators' list and, if they like, words to the author (required with «Другое»). The reasons are read when the
// dialog opens (`loadReasons`), with a retry when that fails; `remove` sends it, `true` once done — the dialog then
// closes and the page shows the post in the author's blog. The server checks the same and that the topic is theirs.
// The sanctions of comments (E15-04b, ADR-0225) ask for a reason in the same dialog, with their own words (`texts`).
import { computed, ref, useId, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import UiModal from '../ui/UiModal.vue'
import { useToast } from '../../composables/useToast'
import { noteMaxLength, removalProblem, type SanctionReason } from '../../api/topic-moderation'
import { t } from '../../i18n'

type ReasonDialogTexts = {
  title: string
  text: string
  confirm: string
  done: string
  failed: string
}

const props = defineProps<{
  /** The reasons a moderator gives; `null` when they could not be read. */
  loadReasons: () => Promise<SanctionReason[] | null>
  /** Removes the post with the reason and the words; `true` once done. */
  remove: (reason: string, note: string | null) => Promise<boolean>
  /** The words of the dialog; those of «Убрать из темы» by default. */
  texts?: ReasonDialogTexts
}>()

const words = computed<ReasonDialogTexts>(
  () =>
    props.texts ?? {
      title: t('post.topicRemoveTitle'),
      text: t('post.topicRemoveText'),
      confirm: t('post.topicRemoveConfirm'),
      done: t('post.topicRemoveDone'),
      failed: t('post.topicActionFailed'),
    },
)

const open = defineModel<boolean>('open', { default: false })

const id = useId()
const toast = useToast()
const reasons = ref<SanctionReason[] | null>(null)
const failed = ref(false)
const reason = ref('')
const note = ref('')
const tried = ref(false)
const sending = ref(false)

const problem = computed(() => removalProblem(reason.value, note.value))
const reasonError = computed(() =>
  tried.value && problem.value === 'reason' ? t('post.topicRemoveReasonMissing') : undefined,
)
const noteError = computed(() => {
  if (!tried.value) return undefined
  if (problem.value === 'note-missing') return t('post.topicRemoveNoteMissing')
  if (problem.value === 'note-long') return t('post.topicRemoveNoteLong')
  return undefined
})

async function load() {
  failed.value = false
  const read = await props.loadReasons()
  reasons.value = read
  failed.value = read === null
}

watch(open, (isOpen) => {
  if (!isOpen) return
  reason.value = ''
  note.value = ''
  tried.value = false
  if (!reasons.value) void load()
})

async function confirm() {
  tried.value = true
  if (problem.value || sending.value) return
  sending.value = true
  try {
    if (await props.remove(reason.value, note.value.trim() || null)) {
      open.value = false
      toast.show(words.value.done, { tone: 'success' })
    } else toast.show(words.value.failed, { tone: 'error' })
  } finally {
    sending.value = false
  }
}
</script>

<template>
  <UiModal v-model:open="open" :title="words.title">
    <div class="topic-remove" data-testid="topic-remove-dialog">
      <p class="topic-remove__text">{{ words.text }}</p>
      <div v-if="failed" class="topic-remove__failed">
        <p role="alert" class="topic-remove__error">{{ t('post.topicRemoveReasonsFailed') }}</p>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
      <template v-else>
        <label :for="`${id}-reason`" class="topic-remove__label">{{ t('post.topicRemoveReason') }}</label>
        <select
          :id="`${id}-reason`"
          v-model="reason"
          class="topic-remove__select"
          data-testid="topic-remove-reason"
          :disabled="!reasons"
          :aria-invalid="reasonError ? 'true' : undefined"
          :aria-describedby="reasonError ? `${id}-reason-error` : undefined"
        >
          <option value="" disabled>{{ t('post.topicRemoveReasonPick') }}</option>
          <option v-for="item in reasons ?? []" :key="item.code" :value="item.code">{{ item.title }}</option>
        </select>
        <p v-if="reasonError" :id="`${id}-reason-error`" class="topic-remove__error">{{ reasonError }}</p>
        <UiField
          v-model="note"
          multiline
          :rows="3"
          :label="t('post.topicRemoveNote')"
          :hint="t('post.topicRemoveNoteHint')"
          :error="noteError"
          :maxlength="noteMaxLength"
          data-testid="topic-remove-note"
        />
      </template>
    </div>
    <template #footer>
      <UiButton variant="secondary" data-autofocus @click="open = false">{{ t('actions.cancel') }}</UiButton>
      <UiButton
        variant="danger"
        :loading="sending"
        :disabled="!reasons"
        data-testid="topic-remove-confirm"
        @click="confirm"
      >
        {{ words.confirm }}
      </UiButton>
    </template>
  </UiModal>
</template>

<style scoped>
.topic-remove,
.topic-remove__failed {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.topic-remove__text {
  margin: 0;
}

.topic-remove__label {
  font-weight: var(--font-weight-medium);
}

.topic-remove__select {
  min-height: var(--size-touch);
  max-width: 100%;
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.topic-remove__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
