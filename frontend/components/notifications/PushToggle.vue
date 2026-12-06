<script setup lang="ts">
// «Push-уведомления» above the feed of /notifications (E12-06, FR-NOTIFY, ADR-0200, docs/ui/notifications.md): one line
// with what push does in this browser and the button «Включить» or «Выключить». Push is asked for only by that button;
// the browser's own question comes after it. Not shown when the browser has no push or push is off on the site; while
// the state is read, a skeleton line; a refusal in the browser is explained instead of the button; a failure is a toast.
import { onMounted } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import type { PushApi } from '../../api/push'
import { usePushSubscription, type PushBrowser } from '../../composables/usePushSubscription'
import { useToast } from '../../composables/useToast'
import { t } from '../../i18n'

const props = defineProps<{ api: PushApi; browser: PushBrowser | null }>()

const toast = useToast()
const { state, busy, load, enable, disable } = usePushSubscription(props.api, props.browser)

onMounted(load)

async function toggle() {
  if (state.value === 'on') {
    if (!(await disable())) toast.show(t('notifications.push.disableFailed'), { tone: 'error' })
  } else if (!(await enable())) {
    toast.show(t('notifications.push.enableFailed'), { tone: 'error' })
  }
}
</script>

<template>
  <section
    v-if="state !== 'hidden'"
    class="push-toggle"
    aria-labelledby="push-toggle-title"
    :aria-busy="state === 'loading'"
    data-testid="push-toggle"
    :data-state="state"
  >
    <UiSkeleton v-if="state === 'loading'" shape="block" height="2.5rem" />
    <template v-else>
      <div class="push-toggle__text">
        <h2 id="push-toggle-title" class="push-toggle__title">{{ t('notifications.push.title') }}</h2>
        <p class="push-toggle__hint" role="status">
          {{
            state === 'on'
              ? t('notifications.push.onText')
              : state === 'denied'
                ? t('notifications.push.denied')
                : t('notifications.push.offText')
          }}
        </p>
      </div>
      <UiButton
        v-if="state !== 'denied'"
        :variant="state === 'on' ? 'secondary' : 'primary'"
        size="sm"
        :loading="busy"
        data-testid="push-toggle-button"
        @click="toggle"
      >
        {{ state === 'on' ? t('notifications.push.disable') : t('notifications.push.enable') }}
      </UiButton>
    </template>
  </section>
</template>

<style scoped>
.push-toggle {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  margin: 0 var(--space-5);
  padding: var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.push-toggle__text {
  display: flex;
  flex: 1 1 16rem;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.push-toggle__title {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.push-toggle__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
