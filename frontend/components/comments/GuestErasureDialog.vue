<script setup lang="ts">
// «Удалить по запросу автора» (E19-18, FR-TG-6, ADR-0256): a moderator of the platform erases a guest comment from
// Telegram for good once its author asked. The dialog says that it cannot be undone and asks where the request came
// from and how the author was recognized: the note goes to the moderators' journal. `erase` sends it, `true` once done —
// the dialog then closes and the comment leaves the page.
import { computed, ref, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import UiModal from '../ui/UiModal.vue'
import { useToast } from '../../composables/useToast'
import { erasureNoteMaxLength } from '../../api/comment-moderation'
import { t } from '../../i18n'

const props = defineProps<{
  /** Erases the comment with the note; `true` once done. */
  erase: (note: string) => Promise<boolean>
}>()

const open = defineModel<boolean>('open', { default: false })
const toast = useToast()
const note = ref('')
const tried = ref(false)
const sending = ref(false)

const noteError = computed(() => {
  if (!tried.value) return undefined
  const trimmed = note.value.trim()
  if (trimmed === '') return t('comments.moderation.eraseNoteMissing')
  if (trimmed.length > erasureNoteMaxLength) return t('comments.moderation.eraseNoteLong')
  return undefined
})

watch(open, (isOpen) => {
  if (!isOpen) return
  note.value = ''
  tried.value = false
})

async function confirm() {
  tried.value = true
  if (noteError.value || sending.value) return
  sending.value = true
  try {
    if (await props.erase(note.value.trim())) {
      open.value = false
      toast.show(t('comments.moderation.eraseDone'), { tone: 'success' })
    } else toast.show(t('comments.moderation.failed'), { tone: 'error' })
  } finally {
    sending.value = false
  }
}
</script>

<template>
  <UiModal v-model:open="open" :title="t('comments.moderation.eraseTitle')">
    <div class="guest-erasure" data-testid="guest-erasure-dialog">
      <p class="guest-erasure__text">{{ t('comments.moderation.eraseText') }}</p>
      <UiField
        v-model="note"
        multiline
        :rows="3"
        :label="t('comments.moderation.eraseNote')"
        :hint="t('comments.moderation.eraseNoteHint')"
        :error="noteError"
        :maxlength="erasureNoteMaxLength"
        data-testid="guest-erasure-note"
      />
    </div>
    <template #footer>
      <UiButton variant="secondary" data-autofocus @click="open = false">{{ t('actions.cancel') }}</UiButton>
      <UiButton variant="danger" :loading="sending" data-testid="guest-erasure-confirm" @click="confirm">
        {{ t('comments.moderation.eraseConfirm') }}
      </UiButton>
    </template>
  </UiModal>
</template>

<style scoped>
.guest-erasure {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.guest-erasure__text {
  margin: 0;
}
</style>
