<script setup lang="ts">
// The table «событие × канал» of the notification settings (E12-05, FR-NOTIFY, docs/ui/settings.md, ADR-0212): a
// checkbox per event and channel. The columns are the channels the API delivers through, so a channel that sends
// nothing has no checkboxes; a row without a channel has an empty cell in its column (the digest comes only by mail,
// E12-07, ADR-0213). What cannot be turned off is checked and disabled, with the reason under the table. A
// choice is saved at once; «Изменения сохранены» confirms it, a failure puts the previous choice back with a toast. A
// skeleton until the settings are read, «Повторить» when they could not be.
import { computed, onMounted, ref, useId } from 'vue'
import {
  notificationChannels,
  notificationEvents,
  type NotificationChannel,
  type NotificationEvent,
  type NotificationSettings,
  type NotificationSettingsApi,
} from '../../api/notification-settings'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: NotificationSettingsApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const settings = ref<NotificationSettings | null>(null)
const toast = useToast()
const id = useId()

const channels = computed(() =>
  notificationChannels.filter((channel) => settings.value?.channels.includes(channel)),
)
const rows = computed(() =>
  (settings.value?.events ?? []).flatMap((row) => {
    const event = notificationEvents.find((known) => known === row.event)
    return event ? [{ row, event }] : []
  }),
)
const hasRequired = computed(() => rows.value.some(({ row }) => row.required.length > 0))

async function load(): Promise<void> {
  state.value = 'loading'
  settings.value = await props.api.load()
  state.value = settings.value ? 'loaded' : 'error'
}
onMounted(load)

type Row = NotificationSettings['events'][number]

// One save after another: two quick presses of one checkbox reach the server in their order.
let saving: Promise<void> = Promise.resolve()
function choose(row: Row, event: NotificationEvent, channel: NotificationChannel, enabled: boolean): void {
  row[channel] = enabled
  saving = saving.then(async () => {
    const saved = await props.api.save(event, channel, enabled)
    if (!saved) row[channel] = !enabled
    toast.show(saved ? t('settings.saved') : t('settings.saveFailed'), { tone: saved ? 'success' : 'error' })
  })
}
</script>

<template>
  <section class="notify" :aria-labelledby="`${id}-title`" data-testid="notification-settings">
    <h2 :id="`${id}-title`" class="notify__title">{{ t('settings.notify.title') }}</h2>

    <div v-if="state === 'loading'" class="notify__body" aria-busy="true" data-testid="notify-loading">
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div v-for="n in notificationEvents.length" :key="n" class="notify__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="notify__body" data-testid="notify-error">
      <p class="notify__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <div v-else class="notify__body">
      <p class="notify__hint">{{ t('settings.notify.hint') }}</p>
      <table class="notify__table" :aria-labelledby="`${id}-title`">
        <thead>
          <tr>
            <th scope="col" class="notify__event">{{ t('settings.notify.event') }}</th>
            <th
              v-for="channel in channels"
              :id="`${id}-${channel}`"
              :key="channel"
              scope="col"
              class="notify__channel"
            >
              {{ t(`settings.notify.channel.${channel}`) }}
            </th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="{ row, event } in rows" :key="event" :data-testid="`notify-${event}`">
            <th :id="`${id}-${event}`" scope="row" class="notify__event notify__event--row">
              {{ t(`settings.notify.events.${event}`) }}
            </th>
            <td v-for="channel in channels" :key="channel" class="notify__channel">
              <label v-if="row.channels.includes(channel)" class="notify__cell">
                <input
                  type="checkbox"
                  class="notify__control"
                  :checked="row[channel]"
                  :disabled="row.required.includes(channel)"
                  :aria-labelledby="`${id}-${event} ${id}-${channel}`"
                  :aria-describedby="row.required.includes(channel) ? `${id}-required` : undefined"
                  :data-testid="`notify-${event}-${channel}`"
                  @change="choose(row, event, channel, ($event.target as HTMLInputElement).checked)"
                />
              </label>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-if="hasRequired" :id="`${id}-required`" class="notify__hint">
        {{ t('settings.notify.required') }}
      </p>
      <p v-if="channels.includes('push')" class="notify__hint" data-testid="notify-push-hint">
        {{ t('settings.notify.pushHint') }}
        <NuxtLink to="/notifications" class="notify__link">{{ t('settings.notify.pushLink') }}</NuxtLink>
      </p>
      <p v-if="channels.includes('mail')" class="notify__hint" data-testid="notify-mail-hint">
        {{ t('settings.notify.mailHint') }}
        <NuxtLink to="/settings/account" class="notify__link">{{ t('settings.notify.mailLink') }}</NuxtLink>
      </p>
    </div>
  </section>
</template>

<style scoped>
.notify,
.notify__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
}

.notify__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.notify__hint {
  margin: 0 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.notify__link {
  color: var(--color-accent);
}

.notify__table {
  width: 100%;
  border-collapse: collapse;
}

.notify__table tr {
  border-bottom: var(--size-border) solid var(--color-border);
}

.notify__event {
  padding: var(--space-2) var(--space-2) var(--space-2) 0;
  text-align: start;
  overflow-wrap: anywhere;
}

.notify__event--row {
  font-weight: var(--font-weight-regular);
}

.notify__channel {
  width: calc(var(--size-touch) + var(--space-3));
  padding: 0;
  text-align: center;
}

.notify__cell {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: var(--size-touch);
  cursor: pointer;
}

.notify__cell:has(:disabled) {
  cursor: default;
}

.notify__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.notify__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>
