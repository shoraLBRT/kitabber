<script setup lang="ts">
// The buttons of an edit of a channel's post offered to its author, in its notification (E19-11b, FR-TG-4, ADR-0254,
// docs/ui/notifications.md): the author edited the post here, so the bridge kept their text. «Показать правку канала»
// reads the channel's version and shows it under the row (the row itself leads to the post with the author's text),
// «Применить» makes it the post's new version, «Оставить свой текст» dismisses it. An answer taken — or an offer no
// longer there — emits `answered`, and the list takes the row away; a refusal (the antispam, the post changed
// meanwhile, a ban, an unconfirmed email) stays under the buttons. The calls come in as `api` (api/telegram-edits.ts),
// so the buttons are tested without a server.
import { computed, ref, useId } from 'vue'
import UiButton from '../ui/UiButton.vue'
import {
  channelText,
  editError,
  isGone,
  isSettled,
  telegramEditsApi,
  type ChannelEdit,
  type EditAction,
  type TelegramEditsApi,
} from '../../api/telegram-edits'
import { useToast } from '../../composables/useToast'
import { t } from '../../i18n'

const props = withDefaults(defineProps<{ postId: string; api?: TelegramEditsApi }>(), { api: undefined })
const emit = defineEmits<{ answered: [action: EditAction] }>()

const busy = ref<EditAction | 'load' | null>(null)
const error = ref<string | null>(null)
const edit = ref<ChannelEdit | null>(null)
const shown = ref(false)
const toast = useToast()
const panel = `telegram-edit-${useId()}`
const text = computed(() => (edit.value ? channelText(edit.value) : ''))
const calls = () => props.api ?? telegramEditsApi()

async function toggle() {
  if (busy.value) return
  if (shown.value || edit.value) {
    shown.value = !shown.value
    return
  }
  busy.value = 'load'
  error.value = null
  const result = await calls().load(props.postId)
  busy.value = null
  if (isSettled(result)) {
    edit.value = result.body as ChannelEdit
    shown.value = true
    return
  }
  if (isGone(result)) {
    toast.show(editError(result))
    emit('answered', 'keep')
    return
  }
  error.value = editError(result)
}

async function answer(action: EditAction) {
  if (busy.value) return
  busy.value = action
  error.value = null
  const result = await calls().answer(props.postId, action)
  busy.value = null
  if (isSettled(result)) {
    toast.show(t(action === 'apply' ? 'telegramEdit.applied' : 'telegramEdit.kept'), { tone: 'success' })
    emit('answered', action)
    return
  }
  if (isGone(result)) {
    toast.show(editError(result))
    emit('answered', action)
    return
  }
  error.value = editError(result)
}
</script>

<template>
  <div class="channel-edit" role="group" :aria-label="t('telegramEdit.actions')" data-testid="telegram-edit">
    <div class="channel-edit__buttons">
      <UiButton
        variant="secondary"
        size="sm"
        :loading="busy === 'load'"
        :busy="busy !== null"
        :aria-expanded="shown ? 'true' : 'false'"
        :aria-controls="panel"
        data-testid="telegram-edit-show"
        @click="toggle()"
        >{{ shown ? t('telegramEdit.hide') : t('telegramEdit.show') }}</UiButton
      >
      <UiButton
        size="sm"
        :loading="busy === 'apply'"
        :busy="busy !== null"
        data-testid="telegram-edit-apply"
        @click="answer('apply')"
        >{{ t('telegramEdit.apply') }}</UiButton
      >
      <UiButton
        variant="ghost"
        size="sm"
        :loading="busy === 'keep'"
        :busy="busy !== null"
        data-testid="telegram-edit-keep"
        @click="answer('keep')"
        >{{ t('telegramEdit.keep') }}</UiButton
      >
    </div>
    <section
      v-if="shown && edit"
      :id="panel"
      class="channel-edit__text"
      :aria-label="t('telegramEdit.channelVersion')"
      data-testid="telegram-edit-text"
    >
      <p class="channel-edit__label">{{ t('telegramEdit.channelVersion') }}</p>
      <p class="channel-edit__body">{{ text || t('telegramEdit.noText') }}</p>
    </section>
    <p v-if="error" class="channel-edit__error" role="alert" data-testid="telegram-edit-error">{{ error }}</p>
  </div>
</template>

<style scoped>
.channel-edit {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: 0 var(--space-5) var(--space-3);
  min-width: 0;
}

.channel-edit__buttons {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
}

.channel-edit__text {
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  min-width: 0;
}

.channel-edit__label {
  margin: 0 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.channel-edit__body {
  margin: 0;
  white-space: pre-line;
  overflow-wrap: anywhere;
}

.channel-edit__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
