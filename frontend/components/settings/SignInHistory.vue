<script setup lang="ts">
// The account's newest sign-ins in the settings (E17-06b, F-07, ADR-0266, docs/ui/settings.md): every sign-in by
// password, code or provider, successful or not, the password resets and changes and «Выйти со всех устройств», with the
// time, the browser and system, and the client's network, so the person notices an attempt that was not theirs. Lines
// older than half a year are gone. Until the list is read the section shows a skeleton, and «Повторить» when it could
// not be. The call comes in as `api` (api/sessions.ts), so the list is tested without a server.
import { onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import type { SignInLine, SignInsApi } from '../../api/sessions'
import { providerName } from '../../api/external-sign-in'
import { dateTimeFormat, t } from '../../i18n'

const props = defineProps<{ api: SignInsApi }>()

const state = ref<'loading' | 'error' | 'ready'>('loading')
const lines = ref<SignInLine[]>([])

const timeFormat = dateTimeFormat({
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
})

const events = [
  'password',
  'code',
  'external',
  'password_reset',
  'password_change',
  'sign_out_everywhere',
] as const
type SignInEventName = (typeof events)[number]

async function load() {
  state.value = 'loading'
  const result = await props.api.load()
  if (result.status !== 200 || !Array.isArray(result.body)) {
    state.value = 'error'
    return
  }
  lines.value = result.body as SignInLine[]
  state.value = 'ready'
}

onMounted(load)

function title(line: SignInLine): string {
  if (!(events as readonly string[]).includes(line.event)) return line.event
  return t(`settings.signInEvents.${line.event as SignInEventName}`, {
    provider: providerName(line.provider ?? ''),
  })
}

function place(line: SignInLine): string {
  return t('settings.signInPlace', {
    device: line.device ?? t('settings.deviceUnknown'),
    network: line.network,
  })
}
</script>

<template>
  <section class="sign-ins" data-testid="sign-ins" :aria-busy="state === 'loading'">
    <h2 class="sign-ins__title">{{ t('settings.signIns') }}</h2>
    <p class="sign-ins__hint">{{ t('settings.signInsHint') }}</p>

    <template v-if="state === 'loading'">
      <span class="visually-hidden" role="status">{{ t('settings.signInsLoading') }}</span>
      <div class="sign-ins__skeleton" data-testid="sign-ins-loading" />
    </template>

    <template v-else-if="state === 'error'">
      <p class="sign-ins__error" role="alert">{{ t('settings.signInsLoadFailed') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </template>

    <p v-else-if="lines.length === 0" class="sign-ins__hint" data-testid="sign-ins-empty">
      {{ t('settings.signInsEmpty') }}
    </p>

    <ul v-else class="sign-ins__list">
      <li
        v-for="(line, index) in lines"
        :key="`${line.at}-${index}`"
        class="sign-ins__item"
        data-testid="sign-in"
        :data-failed="!line.succeeded || undefined"
      >
        <p class="sign-ins__event">
          {{ title(line) }}
          <span :class="line.succeeded ? 'sign-ins__ok' : 'sign-ins__failed'">
            {{ line.succeeded ? t('settings.signInSucceeded') : t('settings.signInFailed') }}
          </span>
        </p>
        <p class="sign-ins__meta">
          <time :datetime="line.at">{{ timeFormat.format(new Date(line.at)) }}</time>
        </p>
        <p class="sign-ins__meta">{{ place(line) }}</p>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.sign-ins {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.sign-ins__title {
  margin: 0;
  font-size: var(--font-size-lg);
}

.sign-ins__list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.sign-ins__item {
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.sign-ins__event,
.sign-ins__meta,
.sign-ins__hint,
.sign-ins__error {
  margin: 0;
  overflow-wrap: anywhere;
}

.sign-ins__meta,
.sign-ins__hint {
  color: var(--color-muted);
}

.sign-ins__ok,
.sign-ins__failed {
  margin-inline-start: var(--space-2);
}

.sign-ins__ok {
  color: var(--color-success);
}

.sign-ins__failed,
.sign-ins__error {
  color: var(--color-danger);
}

.sign-ins__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>
