<script setup lang="ts">
// The text of an own message opened for a change (E13-05, ADR-0216), in place of the text: «Сохранить» or Enter sends it
// (Shift+Enter is a new line, as in the field of a new message), «Отмена» or Escape leaves the text as it was. An unchanged
// text closes the form without a call. A message with pictures may lose its text; another may not. `save` gives the reason
// when the server did not take the change; it stays under the field with the text written.
import { computed, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { messageMaxLength, type ChatMessage } from '../../api/messages'
import { t } from '../../i18n'

const props = defineProps<{ message: ChatMessage; save: (text: string) => Promise<string | null> }>()
const emit = defineEmits<{ close: [] }>()

const draft = ref(props.message.text)
const saving = ref(false)
const failure = ref<string | null>(null)
const field = ref<HTMLTextAreaElement>()
const fieldId = `message-edit-${props.message.id}`
const value = computed(() => draft.value.trim())
const problem = computed(() =>
  value.value.length > messageMaxLength
    ? t('messages.dialog.tooLong', { max: messageMaxLength })
    : failure.value,
)
const savable = computed(
  () => value.value.length <= messageMaxLength && (value.value !== '' || props.message.images.length > 0),
)

async function submit() {
  if (!savable.value || saving.value) return
  if (value.value === props.message.text) {
    emit('close')
    return
  }
  saving.value = true
  try {
    failure.value = await props.save(value.value)
    if (failure.value === null) emit('close')
  } finally {
    saving.value = false
  }
}

function onKeydown(event: KeyboardEvent) {
  if (event.isComposing) return
  if (event.key === 'Enter' && !event.shiftKey) {
    event.preventDefault()
    void submit()
  } else if (event.key === 'Escape') {
    event.preventDefault()
    emit('close')
  }
}

onMounted(() => {
  field.value?.focus()
  field.value?.setSelectionRange(draft.value.length, draft.value.length)
})
</script>

<template>
  <form class="message-edit" data-testid="message-edit" @submit.prevent="submit">
    <label :for="fieldId" class="visually-hidden">{{ t('messages.actions.editText') }}</label>
    <textarea
      :id="fieldId"
      ref="field"
      v-model="draft"
      dir="auto"
      class="message-edit__field"
      rows="3"
      :aria-invalid="problem ? 'true' : undefined"
      :aria-describedby="problem ? `${fieldId}-error` : undefined"
      data-testid="message-edit-text"
      @input="failure = null"
      @keydown="onKeydown"
    />
    <p
      v-if="problem"
      :id="`${fieldId}-error`"
      class="message-edit__error"
      role="alert"
      data-testid="message-edit-error"
    >
      {{ problem }}
    </p>
    <div class="message-edit__actions">
      <UiButton variant="ghost" size="sm" data-testid="message-edit-cancel" @click="emit('close')">
        {{ t('actions.cancel') }}
      </UiButton>
      <UiButton
        type="submit"
        size="sm"
        :disabled="!savable"
        :loading="saving"
        data-testid="message-edit-save"
      >
        {{ t('actions.save') }}
      </UiButton>
    </div>
  </form>
</template>

<style scoped>
.message-edit {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
}

.message-edit__field {
  box-sizing: border-box;
  width: 100%;
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  resize: vertical;
}

.message-edit__field:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

.message-edit__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.message-edit__actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: flex-end;
  gap: var(--space-2);
}
</style>
