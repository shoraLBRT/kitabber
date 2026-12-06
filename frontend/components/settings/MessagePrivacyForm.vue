<script setup lang="ts">
// «Личные сообщения» of the privacy settings (E13-08, FR-MSG, docs/ui/settings.md, ADR-0204): who may write to the
// person — everyone, only the people they follow («Подписки»), or no one. The server holds to it: a refused message
// answers 403 and the dialog screen says why. The black list closes messages on its own, whatever is chosen here. A
// choice is saved at once; «Изменения сохранены» confirms it, a failure puts the previous choice back with a toast. A
// skeleton until the setting is read, «Повторить» when it could not be.
import { onMounted, ref, useId } from 'vue'
import { incomingMessages, type IncomingMessages, type MessagePrivacyApi } from '../../api/preferences'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: MessagePrivacyApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const incoming = ref<IncomingMessages>('everyone')
const toast = useToast()
const id = useId()

const labels: Record<IncomingMessages, string> = {
  everyone: t('settings.incomingEveryone'),
  subscriptions: t('settings.incomingSubscriptions'),
  nobody: t('settings.incomingNobody'),
}

async function load(): Promise<void> {
  state.value = 'loading'
  const saved = await props.api.load()
  if (saved) incoming.value = saved
  state.value = saved ? 'loaded' : 'error'
}
onMounted(load)

async function save(choice: IncomingMessages): Promise<void> {
  const previous = incoming.value
  if (choice === previous) return
  incoming.value = choice
  if (await props.api.save(choice)) {
    toast.show(t('settings.saved'), { tone: 'success' })
  } else {
    incoming.value = previous
    toast.show(t('settings.saveFailed'), { tone: 'error' })
  }
}
</script>

<template>
  <section class="incoming" :aria-labelledby="`${id}-title`" data-testid="message-privacy">
    <h2 :id="`${id}-title`" class="incoming__title">{{ t('settings.incomingMessages') }}</h2>

    <div
      v-if="state === 'loading'"
      class="incoming__body"
      aria-busy="true"
      data-testid="message-privacy-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div v-for="n in 3" :key="n" class="incoming__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="incoming__body" data-testid="message-privacy-error">
      <p class="incoming__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <fieldset v-else class="incoming__body incoming__group" :aria-describedby="`${id}-hint`">
      <legend class="visually-hidden">{{ t('settings.incomingWho') }}</legend>
      <label v-for="choice in incomingMessages" :key="choice" class="incoming__option">
        <input
          type="radio"
          class="incoming__control"
          :name="`${id}-incoming`"
          :value="choice"
          :checked="incoming === choice"
          :data-testid="`incoming-${choice}`"
          @change="save(choice)"
        />
        <span>{{ labels[choice] }}</span>
      </label>
      <p :id="`${id}-hint`" class="incoming__hint">{{ t('settings.incomingHint') }}</p>
    </fieldset>
  </section>
</template>

<style scoped>
.incoming,
.incoming__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.incoming__group {
  margin: 0;
  padding: 0;
  border: 0;
}

.incoming__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.incoming__hint {
  margin: 0 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.incoming__option {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: var(--size-touch);
  cursor: pointer;
}

.incoming__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.incoming__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>
