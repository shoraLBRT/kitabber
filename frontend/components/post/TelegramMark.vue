<script setup lang="ts">
// The mark of a post carried over from a Telegram channel (E19-12, FR-TG-5, ADR-0244): the Telegram icon and «из
// Telegram». It leads to the original in the channel, unless the author hid the link for the channel — then the API
// gives no address and the mark is only a mark.
import { Send } from 'lucide-vue-next'
import { t } from '../../i18n'

defineProps<{ url?: string | null }>()
</script>

<template>
  <a
    v-if="url"
    :href="url"
    class="telegram-mark telegram-mark--link"
    target="_blank"
    rel="noopener noreferrer nofollow"
    :title="t('post.fromTelegramOriginal')"
    :aria-label="`${t('post.fromTelegram')}: ${t('post.fromTelegramOriginal')}`"
    data-testid="telegram-mark"
    ><Send class="telegram-mark__icon" aria-hidden="true" />{{ t('post.fromTelegram') }}</a
  >
  <span v-else class="telegram-mark" data-testid="telegram-mark"
    ><Send class="telegram-mark__icon" aria-hidden="true" />{{ t('post.fromTelegram') }}</span
  >
</template>

<style scoped>
.telegram-mark {
  display: inline-flex;
  align-items: center;
  gap: var(--space-1);
  color: var(--color-muted);
  white-space: nowrap;
}

.telegram-mark--link {
  text-decoration: none;
}

.telegram-mark--link:hover,
.telegram-mark--link:focus-visible {
  color: var(--color-accent);
  text-decoration: underline;
}

.telegram-mark__icon {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  flex: none;
}
</style>
