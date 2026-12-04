<script setup lang="ts">
// «Очистить историю» of «Просмотренные» (E08-10, FR-FEED, ADR-0195): the button asks first in a dialog that says what
// clearing does; «Очистить» erases the person's history of opened posts through the site's server
// (/bff/viewed-feed). Once cleared the dialog closes with a toast and says so (`cleared`); a failure keeps it open
// with a toast.
import { ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import { viewedHistoryApi, type ViewedHistoryApi } from '../../api/feeds'
import { useToast } from '../../composables/useToast'
import { t } from '../../i18n'

const props = defineProps<{ api?: ViewedHistoryApi }>()
const emit = defineEmits<{ cleared: [] }>()

const open = ref(false)
const busy = ref(false)
const toast = useToast()

async function confirm() {
  if (busy.value) return
  busy.value = true
  try {
    if (await (props.api ?? viewedHistoryApi()).clear()) {
      open.value = false
      toast.show(t('feed.viewedCleared'), { tone: 'success' })
      emit('cleared')
    } else toast.show(t('feed.viewedClearFailed'), { tone: 'error' })
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <UiButton variant="secondary" data-testid="viewed-clear" @click="open = true">{{
    t('feed.viewedClear')
  }}</UiButton>
  <UiModal v-model:open="open" :title="t('feed.viewedClearTitle')">
    <p class="viewed-clear__text">{{ t('feed.viewedClearText') }}</p>
    <template #footer>
      <UiButton variant="secondary" data-autofocus @click="open = false">{{ t('actions.cancel') }}</UiButton>
      <UiButton variant="danger" :loading="busy" data-testid="viewed-clear-confirm" @click="confirm">
        {{ t('feed.viewedClear') }}
      </UiButton>
    </template>
  </UiModal>
</template>

<style scoped>
.viewed-clear__text {
  margin: 0;
}
</style>
