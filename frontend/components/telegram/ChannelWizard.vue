<script setup lang="ts">
// The Telegram channels of the own blog and the wizard of a channel (E19-20, FR-TG-1, FR-TG-2, ADR-0238, ADR-0241):
// «Привязка» → «Что переносим» → «Перенос» → «Итог». Linking takes a one-time code: the author makes the platform's bot
// an administrator of the channel and posts the code there; the screen asks the API every `pollMs` until the code is seen
// in a channel and then names it, and the author confirms it is theirs (a copied code must not link someone else's
// channel unseen). The linked channels are listed with «Перенести историю» and «Отвязать»; the import steps are
// ChannelImport. Every failure is told in plain words; 401 sends the person to sign in (the page does it).
// Each channel has its settings under its name (ChannelSettings; E19-16, FR-TG-7, ADR-0249): the relay mode, the topic,
// the filter, the guest comments and the link to the original.
import { computed, onBeforeUnmount, onMounted, ref, useId } from 'vue'
import {
  channelName,
  problemCode,
  type ChannelLinkRequest,
  type ChannelsOutcome,
  type LinkedChannel,
  type OwnChannels,
  type TelegramChannelsApi,
  type UnlinkedPosts,
} from '../../api/telegram-channels'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import ChannelImport, { type ImportPhase } from './ChannelImport.vue'
import ChannelSettings from './ChannelSettings.vue'
import type { Topic } from '../../api/topics'
import { formatDate, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    api: TelegramChannelsApi
    /** The platform bot's username without «@», when the site knows it. */
    bot?: string
    pollMs?: number
    /** The current time; the tests pass a fixed one. */
    now?: () => number
    /** The topics a channel's new posts may go to. */
    topics?: Topic[]
  }>(),
  { bot: '', pollMs: 2000, now: () => Date.now(), topics: () => [] },
)
const emit = defineEmits<{ unauthorized: [] }>()

const state = ref<'loading' | 'error' | 'ready'>('loading')
const view = ref<'list' | 'link' | 'import'>('list')
const channels = ref<LinkedChannel[]>([])
const request = ref<ChannelLinkRequest | null>(null)
const importing = ref<LinkedChannel | null>(null)
const importPhase = ref<ImportPhase>('loading')
const busy = ref<'request' | 'cancel' | 'confirm' | 'unlink' | null>(null)
const failure = ref<string | null>(null)
const unlinking = ref<string | null>(null)
// What becomes of the carried-over posts of the channel being unlinked (FR-TG-1, E19-18): kept unless the author hides them.
const unlinkedPosts = ref<UnlinkedPosts>('keep')
const toast = useToast()
const id = useId()
let timer: ReturnType<typeof setTimeout> | undefined
let alive = true

function take(result: ChannelsOutcome): boolean {
  if (result.status === 401) {
    emit('unauthorized')
    return false
  }
  return true
}

function apply(own: OwnChannels) {
  channels.value = own.channels
  request.value = own.request
}

async function load() {
  state.value = 'loading'
  const result = await props.api.load()
  if (!alive || !take(result)) return
  if (result.status !== 200) {
    state.value = 'error'
    return
  }
  apply(result.body as OwnChannels)
  state.value = 'ready'
  if (request.value) openLink()
}

// While the code waits to be seen, the screen asks again; the author sees the channel appear without a click.
function watchCode() {
  clearTimeout(timer)
  if (alive && view.value === 'link' && request.value && !request.value.seen && !expired.value)
    timer = setTimeout(check, props.pollMs)
}

async function check() {
  const result = await props.api.load()
  if (!alive || !take(result)) return
  if (result.status === 200) apply(result.body as OwnChannels)
  watchCode()
}

function openLink() {
  view.value = 'link'
  failure.value = null
  watchCode()
}

async function newCode() {
  busy.value = 'request'
  failure.value = null
  const result = await props.api.request()
  busy.value = null
  if (!alive || !take(result)) return
  if (result.status !== 200) {
    failure.value = t('telegram.link.codeFailed')
    return
  }
  request.value = result.body as ChannelLinkRequest
  openLink()
}

async function cancel() {
  busy.value = 'cancel'
  const result = await props.api.cancel()
  busy.value = null
  if (!alive || !take(result)) return
  if (result.status !== 204 && result.status !== 200) {
    toast.show(t('telegram.actionFailed'), { tone: 'error' })
    return
  }
  request.value = null
  backToList()
}

async function confirm() {
  busy.value = 'confirm'
  failure.value = null
  const result = await props.api.confirm()
  busy.value = null
  if (!alive || !take(result)) return
  if (result.status === 200) {
    const linked = result.body as LinkedChannel
    channels.value = [...channels.value.filter((c) => c.channel !== linked.channel), linked]
    request.value = null
    toast.show(t('telegram.link.linked'), { tone: 'success' })
    openImport(linked)
    return
  }
  switch (problemCode(result.body)) {
    case 'channel_taken':
      failure.value = t('telegram.link.taken')
      break
    case 'channel_code_expired':
      failure.value = t('telegram.link.expired')
      break
    case 'channel_code_not_seen':
      failure.value = t('telegram.link.notSeen')
      // The request may have been replaced elsewhere: read it again.
      void check()
      break
    default:
      failure.value = t('telegram.actionFailed')
  }
}

function startUnlinking(channel: LinkedChannel) {
  unlinkedPosts.value = 'keep'
  unlinking.value = channel.channel
}

async function unlink(channel: LinkedChannel) {
  busy.value = 'unlink'
  const result = await props.api.unlink(channel.channel, unlinkedPosts.value)
  busy.value = null
  unlinking.value = null
  if (!alive || !take(result)) return
  if (result.status === 204 || result.status === 200 || result.status === 404) {
    channels.value = channels.value.filter((c) => c.channel !== channel.channel)
    toast.show(t('telegram.unlinked'), { tone: 'success' })
  } else toast.show(t('telegram.actionFailed'), { tone: 'error' })
}

function changed(channel: LinkedChannel) {
  if (alive) channels.value = channels.value.map((c) => (c.channel === channel.channel ? channel : c))
}

function openImport(channel: LinkedChannel) {
  clearTimeout(timer)
  importing.value = channel
  importPhase.value = 'loading'
  view.value = 'import'
}

function backToList() {
  clearTimeout(timer)
  importing.value = null
  failure.value = null
  view.value = 'list'
}

onMounted(load)
onBeforeUnmount(() => {
  alive = false
  clearTimeout(timer)
})

const expired = computed(() => !!request.value && Date.parse(request.value.expiresAt) <= props.now())
const seen = computed(() => request.value?.seen ?? null)
const botName = computed(() => (props.bot ? `@${props.bot}` : t('telegram.link.platformBot')))

const steps = computed(() => [
  t('telegram.step.link'),
  t('telegram.step.choose'),
  t('telegram.step.progress'),
  t('telegram.step.result'),
])
const step = computed(() => {
  if (view.value === 'link') return 0
  if (view.value !== 'import') return -1
  return { loading: 1, error: 1, choose: 1, progress: 2, result: 3 }[importPhase.value]
})

async function copy(code: string) {
  try {
    await navigator.clipboard.writeText(code)
    toast.show(t('telegram.link.copied'), { tone: 'success' })
  } catch {
    toast.show(t('telegram.link.copyFailed'), { tone: 'error' })
  }
}

const time = (value: string) =>
  formatDate(value, { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' })
const date = (value: string) => formatDate(value, { day: 'numeric', month: 'long', year: 'numeric' })
</script>

<template>
  <section class="wizard" :aria-labelledby="`${id}-title`" data-testid="telegram-channels">
    <h2 :id="`${id}-title`" class="wizard__title">{{ t('telegram.title') }}</h2>

    <ol
      v-if="step >= 0"
      class="wizard__steps"
      :aria-label="t('telegram.stepsLabel')"
      data-testid="telegram-steps"
    >
      <li
        v-for="(label, index) in steps"
        :key="label"
        :class="[
          'wizard__step',
          { 'wizard__step--done': index < step, 'wizard__step--current': index === step },
        ]"
        :aria-current="index === step ? 'step' : undefined"
      >
        <span class="wizard__step-number" aria-hidden="true">{{ index + 1 }}</span>
        <span class="wizard__step-label">{{ label }}</span>
      </li>
    </ol>

    <div v-if="state === 'loading'" class="wizard__body" aria-busy="true" data-testid="telegram-loading">
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div class="wizard__skeleton" />
      <div class="wizard__skeleton wizard__skeleton--short" />
    </div>

    <div v-else-if="state === 'error'" class="wizard__body" data-testid="telegram-error">
      <p class="wizard__text" role="alert">{{ t('telegram.loadFailed') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <!-- Step 1: the code, where to post it, and the channel it was seen in. -->
    <div v-else-if="view === 'link'" class="wizard__body" data-testid="telegram-link">
      <template v-if="!request || expired">
        <p class="wizard__text">{{ expired ? t('telegram.link.expired') : t('telegram.link.lead') }}</p>
        <p v-if="failure" class="wizard__failure" role="alert" data-testid="telegram-failure">
          {{ failure }}
        </p>
        <div class="wizard__actions">
          <UiButton :loading="busy === 'request'" data-testid="telegram-new-code" @click="newCode()">
            {{ t('telegram.link.getCode') }}
          </UiButton>
          <UiButton variant="ghost" @click="request ? cancel() : backToList()">{{
            t('telegram.cancel')
          }}</UiButton>
        </div>
      </template>

      <template v-else>
        <ol class="wizard__how">
          <li>
            {{ t('telegram.link.howBot', { bot: botName }) }}
            <a
              v-if="bot"
              :href="`https://t.me/${bot}`"
              class="wizard__link"
              target="_blank"
              rel="noopener noreferrer"
            >
              {{ t('telegram.link.openBot') }}
            </a>
          </li>
          <li>{{ t('telegram.link.howPost') }}</li>
          <li>{{ t('telegram.link.howConfirm') }}</li>
        </ol>

        <div class="wizard__code-box">
          <code class="wizard__code" data-testid="telegram-code">{{ request.code }}</code>
          <UiButton variant="secondary" size="sm" @click="copy(request.code)">{{
            t('telegram.link.copy')
          }}</UiButton>
        </div>
        <p class="wizard__text">{{ t('telegram.link.validUntil', { time: time(request.expiresAt) }) }}</p>

        <div v-if="seen" class="wizard__seen" data-testid="telegram-seen">
          <p class="wizard__seen-text">
            {{ t('telegram.link.seenIn') }}
            <a
              v-if="seen.url"
              :href="seen.url"
              class="wizard__link"
              target="_blank"
              rel="noopener noreferrer"
              data-testid="telegram-seen-channel"
            >
              {{ channelName(seen) }}
            </a>
            <strong v-else data-testid="telegram-seen-channel">{{ channelName(seen) }}</strong>
          </p>
          <p class="wizard__text">{{ t('telegram.link.seenHint') }}</p>
        </div>
        <p v-else class="wizard__waiting" role="status" data-testid="telegram-waiting">
          {{ t('telegram.link.waiting') }}
        </p>

        <p v-if="failure" class="wizard__failure" role="alert" data-testid="telegram-failure">
          {{ failure }}
        </p>

        <div class="wizard__actions">
          <UiButton
            v-if="seen"
            :loading="busy === 'confirm'"
            data-testid="telegram-confirm"
            @click="confirm()"
          >
            {{ t('telegram.link.confirm') }}
          </UiButton>
          <UiButton v-else variant="secondary" data-testid="telegram-check" @click="check()">
            {{ t('telegram.link.check') }}
          </UiButton>
          <UiButton
            v-if="seen"
            variant="secondary"
            :loading="busy === 'request'"
            data-testid="telegram-not-mine"
            @click="newCode()"
          >
            {{ t('telegram.link.notMine') }}
          </UiButton>
          <UiButton
            variant="ghost"
            :loading="busy === 'cancel'"
            data-testid="telegram-cancel"
            @click="cancel()"
          >
            {{ t('telegram.cancel') }}
          </UiButton>
        </div>
      </template>
    </div>

    <!-- Steps 2–4: one channel's import. -->
    <ChannelImport
      v-else-if="view === 'import' && importing"
      :key="importing.channel"
      :api="api"
      :channel="importing.channel"
      :name="channelName(importing)"
      :poll-ms="pollMs"
      @phase="importPhase = $event"
      @back="backToList()"
      @unauthorized="emit('unauthorized')"
    />

    <!-- The linked channels. -->
    <div v-else class="wizard__body" data-testid="telegram-list">
      <template v-if="channels.length === 0">
        <p class="wizard__empty" data-testid="telegram-empty">{{ t('telegram.empty') }}</p>
        <p class="wizard__text">{{ t('telegram.emptyText') }}</p>
      </template>
      <ul v-else class="wizard__channels">
        <li
          v-for="channel in channels"
          :key="channel.channel"
          class="wizard__channel"
          data-testid="telegram-channel"
        >
          <div class="wizard__channel-head">
            <a
              v-if="channel.url"
              :href="channel.url"
              class="wizard__channel-name"
              target="_blank"
              rel="noopener noreferrer"
            >
              {{ channelName(channel) }}
            </a>
            <span v-else class="wizard__channel-name">{{ channelName(channel) }}</span>
            <span class="wizard__text">{{ t('telegram.linkedAt', { date: date(channel.linkedAt) }) }}</span>
          </div>
          <ChannelSettings
            :channel="channel"
            :api="api"
            :topics="topics"
            @changed="changed"
            @unauthorized="emit('unauthorized')"
          />
          <div
            v-if="unlinking === channel.channel"
            class="wizard__unlink"
            data-testid="telegram-unlink-confirm"
          >
            <p class="wizard__text" role="alert">{{ t('telegram.unlinkWarning') }}</p>
            <fieldset class="wizard__unlink-choice" data-testid="telegram-unlink-posts">
              <legend class="wizard__unlink-legend">{{ t('telegram.unlinkPosts') }}</legend>
              <label class="wizard__unlink-option">
                <input v-model="unlinkedPosts" type="radio" :name="`${id}-unlink-posts`" value="keep" />
                {{ t('telegram.unlinkKeepPosts') }}
              </label>
              <label class="wizard__unlink-option">
                <input v-model="unlinkedPosts" type="radio" :name="`${id}-unlink-posts`" value="hide" />
                {{ t('telegram.unlinkHidePosts') }}
              </label>
            </fieldset>
            <p class="wizard__text">{{ t('telegram.unlinkGuestComments') }}</p>
            <div class="wizard__actions">
              <UiButton
                variant="danger"
                size="sm"
                :loading="busy === 'unlink'"
                data-testid="telegram-unlink-yes"
                @click="unlink(channel)"
              >
                {{ t('telegram.unlink') }}
              </UiButton>
              <UiButton variant="ghost" size="sm" @click="unlinking = null">{{
                t('telegram.cancel')
              }}</UiButton>
            </div>
          </div>
          <div v-else class="wizard__actions">
            <UiButton size="sm" data-testid="telegram-import" @click="openImport(channel)">
              {{ t('telegram.importHistory') }}
            </UiButton>
            <UiButton
              variant="ghost"
              size="sm"
              data-testid="telegram-unlink"
              @click="startUnlinking(channel)"
            >
              {{ t('telegram.unlink') }}
            </UiButton>
          </div>
        </li>
      </ul>
      <p v-if="failure" class="wizard__failure" role="alert" data-testid="telegram-failure">{{ failure }}</p>
      <div>
        <UiButton
          :variant="channels.length ? 'secondary' : 'primary'"
          :loading="busy === 'request'"
          data-testid="telegram-link-start"
          @click="newCode()"
        >
          {{ channels.length ? t('telegram.linkAnother') : t('telegram.link.start') }}
        </UiButton>
      </div>
    </div>
  </section>
</template>

<style scoped>
.wizard {
  display: flex;
  flex-direction: column;
  gap: var(--space-5);
  min-width: 0;
}

.wizard__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.wizard__steps {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.wizard__step {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.wizard__step-number {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: var(--space-6);
  height: var(--space-6);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-full);
  font-weight: var(--font-weight-medium);
}

.wizard__step--done .wizard__step-number {
  border-color: var(--color-success);
  color: var(--color-success);
}

.wizard__step--current {
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
}

.wizard__step--current .wizard__step-number {
  border-color: var(--color-accent);
  background: var(--color-accent);
  color: var(--color-on-accent);
}

.wizard__step-label {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.wizard__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.wizard__text {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.wizard__empty {
  margin: 0;
  font-weight: var(--font-weight-medium);
}

.wizard__failure {
  margin: 0;
  color: var(--color-danger);
}

.wizard__waiting {
  margin: 0;
}

.wizard__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
}

.wizard__how {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding-left: var(--space-5);
}

.wizard__link {
  color: var(--color-accent);
}

.wizard__code-box {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-3);
  padding: var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.wizard__code {
  font-family: var(--font-family-mono);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
  letter-spacing: var(--letter-spacing-normal);
  overflow-wrap: anywhere;
  user-select: all;
}

.wizard__seen {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-4);
  border: var(--size-border) solid var(--color-success);
  border-radius: var(--radius-md);
}

.wizard__seen-text {
  margin: 0;
  overflow-wrap: anywhere;
}

.wizard__channels {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  margin: 0;
  padding: 0;
  list-style: none;
}

.wizard__channel {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding: var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.wizard__channel-head {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.wizard__channel-name {
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.wizard__unlink {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.wizard__unlink-choice {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.wizard__unlink-legend {
  padding: 0;
  font-weight: var(--font-weight-medium);
}

/* At 320 px a choice wraps under its button instead of widening the page. */
.wizard__unlink-option {
  display: flex;
  align-items: flex-start;
  gap: var(--space-2);
  min-height: var(--size-touch);
  overflow-wrap: anywhere;
}

.wizard__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.wizard__skeleton--short {
  width: 60%;
}

@media (max-width: 639px) {
  .wizard__step-label {
    display: none;
  }

  .wizard__step--current .wizard__step-label {
    display: inline;
  }

  .wizard__steps {
    grid-template-columns: auto auto auto auto;
    justify-content: start;
    gap: var(--space-3);
  }
}
</style>
