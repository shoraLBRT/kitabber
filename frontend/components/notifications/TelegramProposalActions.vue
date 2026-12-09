<script setup lang="ts">
// The buttons of a proposal of a channel's post in its notification (E19-10, FR-TG-4, ADR-0243,
// docs/ui/notifications.md): «Опубликовать» publishes the draft in one request, «Править» opens the editor with its
// blocks, «Пропустить» deletes the draft, and the relay does not bring the post back. An answer taken — or a proposal
// no longer there — emits `answered`, and the list takes the row away; a refusal (the checks of publishing, the
// antispam, a ban, an unconfirmed email) stays under the buttons. The calls come in as `api`
// (api/telegram-proposals.ts), so the buttons are tested without a server.
import { ref, resolveComponent } from 'vue'
import UiButton from '../ui/UiButton.vue'
import {
  isAnswered,
  isGone,
  proposalEditorPath,
  proposalError,
  telegramProposalsApi,
  type ProposalAction,
  type TelegramProposalsApi,
} from '../../api/telegram-proposals'
import { useToast } from '../../composables/useToast'
import { t } from '../../i18n'

const props = withDefaults(defineProps<{ postId: string; api?: TelegramProposalsApi }>(), { api: undefined })
const emit = defineEmits<{ answered: [action: ProposalAction]; open: [] }>()

const busy = ref<ProposalAction | null>(null)
const error = ref<string | null>(null)
const toast = useToast()
const link = resolveComponent('NuxtLink')

async function answer(action: ProposalAction) {
  if (busy.value) return
  busy.value = action
  error.value = null
  const result = await (props.api ?? telegramProposalsApi()).answer(props.postId, action)
  busy.value = null
  if (isAnswered(result)) {
    toast.show(t(action === 'publish' ? 'telegramProposal.published' : 'telegramProposal.skipped'), {
      tone: 'success',
    })
    emit('answered', action)
    return
  }
  if (isGone(result)) {
    toast.show(proposalError(result))
    emit('answered', action)
    return
  }
  error.value = proposalError(result)
}
</script>

<template>
  <div
    class="proposal"
    role="group"
    :aria-label="t('telegramProposal.actions')"
    data-testid="telegram-proposal"
  >
    <div class="proposal__buttons">
      <UiButton
        size="sm"
        :loading="busy === 'publish'"
        :busy="busy !== null"
        data-testid="telegram-proposal-publish"
        @click="answer('publish')"
        >{{ t('telegramProposal.publish') }}</UiButton
      >
      <component
        :is="link"
        :to="proposalEditorPath(postId)"
        class="proposal__edit"
        data-testid="telegram-proposal-edit"
        @click="emit('open')"
        >{{ t('telegramProposal.edit') }}</component
      >
      <UiButton
        variant="ghost"
        size="sm"
        :loading="busy === 'skip'"
        :busy="busy !== null"
        data-testid="telegram-proposal-skip"
        @click="answer('skip')"
        >{{ t('telegramProposal.skip') }}</UiButton
      >
    </div>
    <p v-if="error" class="proposal__error" role="alert" data-testid="telegram-proposal-error">{{ error }}</p>
  </div>
</template>

<style scoped>
.proposal {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: 0 var(--space-5) var(--space-3);
}

.proposal__buttons {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
}

.proposal__edit {
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  font-size: var(--font-size-sm);
}

.proposal__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
