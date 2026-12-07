<script setup lang="ts">
// The page of a letter's unsubscribe link (E12-08, FR-NOTIFY, ADR-0214). It says what the link turns off and waits for the
// button; then it offers «Вернуть» for an hour and the way to the detailed settings. A link nobody signed leads to the
// settings too; a failure can be tried again. The result is announced (role="status") and the focus stays on the page's
// heading, since the pressed button is gone.
import { computed, nextTick, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import type { MailList, UnsubscribeApi } from '../../api/unsubscribe'
import type { RegistrationOutcome } from '../../api/registration'
import { t } from '../../i18n'

const props = defineProps<{ api: UnsubscribeApi; token: string }>()

const state = ref<'loading' | 'invalid' | 'error' | 'ask' | 'off' | 'back'>('loading')
const list = ref<MailList>('notifications')
const undo = ref<string | null>(null)
const busy = ref(false)
const failed = ref(false)
const title = ref<HTMLElement>()

const texts = computed(() =>
  list.value === 'digest'
    ? { ask: t('unsubscribe.askDigest'), off: t('unsubscribe.offDigest'), back: t('unsubscribe.backDigest') }
    : {
        ask: t('unsubscribe.askNotifications'),
        off: t('unsubscribe.offNotifications'),
        back: t('unsubscribe.backNotifications'),
      },
)

interface Answer {
  list?: string
  subscribed?: boolean
  undo?: string | null
}

const answerOf = (result: RegistrationOutcome) => (result.status === 200 ? (result.body as Answer) : null)

async function check() {
  state.value = 'loading'
  const result = await props.api.check(props.token)
  const answer = answerOf(result)
  if (!answer) {
    state.value = result.status === 404 ? 'invalid' : 'error'
    return
  }
  list.value = answer.list === 'digest' ? 'digest' : 'notifications'
  state.value = answer.subscribed ? 'ask' : 'off'
}

async function act(call: () => Promise<RegistrationOutcome>, done: (answer: Answer) => void) {
  if (busy.value) return
  busy.value = true
  failed.value = false
  const answer = answerOf(await call())
  busy.value = false
  if (!answer) {
    failed.value = true
    return
  }
  done(answer)
  await nextTick()
  title.value?.focus()
}

const unsubscribe = () =>
  act(
    () => props.api.unsubscribe(props.token),
    (answer) => {
      undo.value = answer.undo ?? null
      state.value = 'off'
    },
  )

const bringBack = () =>
  act(
    () => props.api.undo(undo.value ?? ''),
    () => {
      undo.value = null
      state.value = 'back'
    },
  )

onMounted(check)
</script>

<template>
  <section
    class="unsubscribe"
    aria-labelledby="unsubscribe-title"
    data-testid="unsubscribe"
    :data-state="state"
  >
    <h1 id="unsubscribe-title" ref="title" class="unsubscribe__title" tabindex="-1">
      {{ t('unsubscribe.title') }}
    </h1>
    <div role="status" class="unsubscribe__status">
      <template v-if="state === 'loading'">
        <span class="visually-hidden">{{ t('unsubscribe.loading') }}</span>
        <UiSkeleton size="sm" width="80%" />
      </template>
      <p v-else-if="state === 'invalid'">{{ t('unsubscribe.invalid') }}</p>
      <p v-else-if="state === 'error'">{{ t('unsubscribe.failed') }}</p>
      <template v-else>
        <p>{{ texts[state] }}</p>
        <p v-if="state !== 'back'" class="unsubscribe__hint">{{ t('unsubscribe.others') }}</p>
      </template>
    </div>
    <p v-if="failed" role="alert" class="unsubscribe__error">{{ t('unsubscribe.actionFailed') }}</p>
    <div class="unsubscribe__actions">
      <UiButton v-if="state === 'error'" variant="secondary" @click="check">{{ t('common.retry') }}</UiButton>
      <UiButton v-if="state === 'ask'" :loading="busy" @click="unsubscribe">
        {{ t('unsubscribe.action') }}
      </UiButton>
      <UiButton v-if="state === 'off' && undo" variant="secondary" :loading="busy" @click="bringBack">
        {{ t('unsubscribe.undo') }}
      </UiButton>
      <NuxtLink v-if="state !== 'loading'" to="/settings/notifications" class="unsubscribe__settings">
        {{ t('unsubscribe.settings') }}
      </NuxtLink>
    </div>
  </section>
</template>

<style scoped>
.unsubscribe {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  padding: var(--space-5);
}

.unsubscribe__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.unsubscribe__status {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.unsubscribe__status p,
.unsubscribe__error {
  margin: 0;
}

.unsubscribe__status .unsubscribe__hint {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.unsubscribe__error {
  color: var(--color-danger);
}

.unsubscribe__actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-4);
}

.unsubscribe__settings {
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  color: var(--color-accent);
}
</style>
