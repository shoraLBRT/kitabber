<script setup lang="ts">
// The settings of one linked channel (E19-16, FR-TG-7, ADR-0249) under its name in /settings/telegram: what becomes of
// its new posts («По подтверждению» by default, ADR-0242), where they go (the blog or a topic), which of them are carried
// (a hashtag, the kinds, the shortest text), the guest comments from its discussion group (off by default, ADR-0245),
// the announcements of the platform's posts in the channel (off by default, E19-19, ADR-0257) and the link to the
// original (E19-12, ADR-0244). A select or a box is saved as soon as it changes and goes back to what the
// server keeps when the save fails; the filter is saved with «Сохранить фильтр» after the form's own checks. Each change
// applies to the channel's next post.
import { computed, ref, useId, watch } from 'vue'
import {
  channelKinds,
  filterHashtagMaxLength,
  filterMinLengthMax,
  type ChannelKind,
  type ChannelRelayMode,
  type ChannelsOutcome,
  type LinkedChannel,
  type TelegramChannelsApi,
} from '../../api/telegram-channels'
import type { Topic } from '../../api/topics'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{ channel: LinkedChannel; api: TelegramChannelsApi; topics?: Topic[] }>(),
  { topics: () => [] },
)
const emit = defineEmits<{ changed: [channel: LinkedChannel]; unauthorized: [] }>()

const relayModes: ChannelRelayMode[] = ['confirm', 'auto', 'off']
const ownBlog = ''
const id = useId()
const toast = useToast()
const busy = ref(false)

const hashtag = ref('')
const kinds = ref<ChannelKind[]>([])
const minLength = ref('0')
const errors = ref<{ hashtag?: string; kinds?: string; minLength?: string }>({})

function resetFilter() {
  hashtag.value = props.channel.filter.hashtag ? `#${props.channel.filter.hashtag}` : ''
  kinds.value = channelKinds.filter((k) => props.channel.filter.kinds.includes(k))
  minLength.value = String(props.channel.filter.minLength)
  errors.value = {}
}
watch(() => props.channel.filter, resetFilter, { immediate: true })

// A topic chosen before it left the list (hidden since) is still shown, so the select does not lie about the setting.
const topicOptions = computed(() => {
  const chosen = props.channel.topicId
  const known = props.topics.map((topic) => ({ id: topic.id, name: topic.name }))
  return chosen && !known.some((topic) => topic.id === chosen)
    ? [...known, { id: chosen, name: t('telegram.settings.topicGone') }]
    : known
})

async function save(call: () => Promise<ChannelsOutcome>, done: string): Promise<ChannelsOutcome | null> {
  busy.value = true
  const result = await call()
  busy.value = false
  if (result.status === 401) {
    emit('unauthorized')
    return null
  }
  if (result.status === 200 && result.body) {
    emit('changed', result.body as LinkedChannel)
    toast.show(done, { tone: 'success' })
  } else if (result.status !== 400) toast.show(t('telegram.actionFailed'), { tone: 'error' })
  return result
}

async function changeRelay(select: HTMLSelectElement) {
  const mode = select.value as ChannelRelayMode
  const result = await save(() => props.api.relay(props.channel.channel, mode), t('telegram.settings.saved'))
  if (result?.status !== 200) select.value = props.channel.relay
}

async function changeTopic(select: HTMLSelectElement) {
  const topicId = select.value === ownBlog ? null : select.value
  const result = await save(
    () => props.api.topic(props.channel.channel, topicId),
    t('telegram.settings.saved'),
  )
  if (result?.status !== 200) {
    select.value = props.channel.topicId ?? ownBlog
    if (result?.status === 400) toast.show(t('telegram.settings.topicRefused'), { tone: 'error' })
  }
}

async function changeOriginalLink(box: HTMLInputElement) {
  const shown = box.checked
  const done = t(shown ? 'telegram.originalLinkShown' : 'telegram.originalLinkHidden')
  const result = await save(() => props.api.originalLink(props.channel.channel, shown), done)
  if (result?.status !== 200) box.checked = props.channel.originalLink
}

async function changeGuestComments(box: HTMLInputElement) {
  const taken = box.checked
  const done = t(taken ? 'telegram.settings.guestCommentsOn' : 'telegram.settings.guestCommentsOff')
  const result = await save(() => props.api.guestComments(props.channel.channel, taken), done)
  if (result?.status !== 200) box.checked = props.channel.guestComments
}

async function changeAnnouncements(box: HTMLInputElement) {
  const announced = box.checked
  const done = t(announced ? 'telegram.settings.announcementsOn' : 'telegram.settings.announcementsOff')
  const result = await save(() => props.api.announcements(props.channel.channel, announced), done)
  if (result?.status !== 200) box.checked = props.channel.announcements
}

const hashtagForm = /^[\p{L}\p{N}_]*$/u

function filterErrors() {
  const found: { hashtag?: string; kinds?: string; minLength?: string } = {}
  const tag = hashtag.value.trim().replace(/^#/, '')
  if (!hashtagForm.test(tag) || tag.length > filterHashtagMaxLength)
    found.hashtag = t('telegram.settings.hashtagInvalid', { max: filterHashtagMaxLength })
  if (kinds.value.length === 0) found.kinds = t('telegram.settings.kindsEmpty')
  const length = minLength.value.trim()
  if (!/^\d+$/.test(length) || Number(length) > filterMinLengthMax)
    found.minLength = t('telegram.settings.minLengthInvalid', { max: filterMinLengthMax })
  return found
}

async function saveFilter() {
  errors.value = filterErrors()
  if (Object.keys(errors.value).length > 0) return
  const tag = hashtag.value.trim().replace(/^#/, '')
  const result = await save(
    () =>
      props.api.filter(props.channel.channel, {
        hashtag: tag === '' ? null : tag,
        kinds: channelKinds.filter((k) => kinds.value.includes(k)),
        minLength: Number(minLength.value.trim()),
      }),
    t('telegram.settings.filterSaved'),
  )
  if (result?.status === 400) {
    const fields = (result.body as { errors?: Record<string, string[]> } | undefined)?.errors ?? {}
    errors.value = {
      hashtag: fields.hashtag?.[0],
      kinds: fields.kinds?.[0],
      minLength: fields.minLength?.[0],
    }
  }
}
</script>

<template>
  <div class="channel-settings" data-testid="telegram-settings">
    <div class="channel-settings__row">
      <label :for="`${id}-relay`" class="channel-settings__label">{{ t('telegram.settings.relay') }}</label>
      <select
        :id="`${id}-relay`"
        class="channel-settings__select"
        :value="channel.relay"
        :disabled="busy"
        :aria-describedby="`${id}-relay-hint`"
        data-testid="telegram-relay"
        @change="changeRelay($event.target as HTMLSelectElement)"
      >
        <option v-for="mode in relayModes" :key="mode" :value="mode">
          {{ t(`telegram.settings.relayMode.${mode}`) }}
        </option>
      </select>
      <p :id="`${id}-relay-hint`" class="channel-settings__hint">
        {{ t(`telegram.settings.relayHint.${channel.relay as ChannelRelayMode}`) }}
      </p>
    </div>

    <div class="channel-settings__row">
      <label :for="`${id}-topic`" class="channel-settings__label">{{ t('telegram.settings.topic') }}</label>
      <select
        :id="`${id}-topic`"
        class="channel-settings__select"
        :value="channel.topicId ?? ownBlog"
        :disabled="busy"
        data-testid="telegram-topic"
        @change="changeTopic($event.target as HTMLSelectElement)"
      >
        <option :value="ownBlog">{{ t('telegram.settings.ownBlog') }}</option>
        <option v-for="topic in topicOptions" :key="topic.id" :value="topic.id">{{ topic.name }}</option>
      </select>
    </div>

    <form
      class="channel-settings__filter"
      novalidate
      data-testid="telegram-filter"
      @submit.prevent="saveFilter"
    >
      <p class="channel-settings__label">{{ t('telegram.settings.filter') }}</p>
      <p class="channel-settings__hint">{{ t('telegram.settings.filterHint') }}</p>
      <UiField
        v-model="hashtag"
        :label="t('telegram.settings.hashtag')"
        :hint="t('telegram.settings.hashtagHint')"
        :error="errors.hashtag"
        :placeholder="t('telegram.settings.hashtagPlaceholder')"
        autocomplete="off"
        data-testid="telegram-filter-hashtag"
      />
      <fieldset
        class="channel-settings__kinds"
        :aria-describedby="errors.kinds ? `${id}-kinds-error` : undefined"
        :aria-invalid="errors.kinds ? 'true' : undefined"
      >
        <legend class="channel-settings__label">{{ t('telegram.settings.kinds') }}</legend>
        <label v-for="kind in channelKinds" :key="kind" class="channel-settings__check">
          <input
            v-model="kinds"
            type="checkbox"
            :value="kind"
            :data-testid="`telegram-filter-kind-${kind}`"
          />
          {{ t(`telegram.settings.kind.${kind}`) }}
        </label>
        <p v-if="errors.kinds" :id="`${id}-kinds-error`" class="channel-settings__error">
          {{ errors.kinds }}
        </p>
      </fieldset>
      <UiField
        v-model="minLength"
        :label="t('telegram.settings.minLength')"
        :hint="t('telegram.settings.minLengthHint')"
        :error="errors.minLength"
        inputmode="numeric"
        autocomplete="off"
        data-testid="telegram-filter-min-length"
      />
      <div>
        <UiButton
          type="submit"
          variant="secondary"
          size="sm"
          :loading="busy"
          data-testid="telegram-filter-save"
        >
          {{ t('telegram.settings.filterSave') }}
        </UiButton>
      </div>
    </form>

    <div class="channel-settings__row">
      <label class="channel-settings__check">
        <input
          type="checkbox"
          :checked="channel.guestComments"
          :disabled="busy"
          :aria-describedby="`${id}-guests`"
          data-testid="telegram-guest-comments"
          @change="changeGuestComments($event.target as HTMLInputElement)"
        />
        {{ t('telegram.settings.guestComments') }}
      </label>
      <p :id="`${id}-guests`" class="channel-settings__hint">
        {{ t('telegram.settings.guestCommentsHint') }}
      </p>
    </div>

    <div class="channel-settings__row">
      <label class="channel-settings__check">
        <input
          type="checkbox"
          :checked="channel.announcements"
          :disabled="busy"
          :aria-describedby="`${id}-announcements`"
          data-testid="telegram-announcements"
          @change="changeAnnouncements($event.target as HTMLInputElement)"
        />
        {{ t('telegram.settings.announcements') }}
      </label>
      <p :id="`${id}-announcements`" class="channel-settings__hint">
        {{ t('telegram.settings.announcementsHint') }}
      </p>
    </div>

    <div class="channel-settings__row">
      <label class="channel-settings__check">
        <input
          type="checkbox"
          :checked="channel.originalLink"
          :disabled="busy"
          :aria-describedby="`${id}-link`"
          data-testid="telegram-original-link"
          @change="changeOriginalLink($event.target as HTMLInputElement)"
        />
        {{ t('telegram.originalLink') }}
      </label>
      <p :id="`${id}-link`" class="channel-settings__hint">{{ t('telegram.originalLinkHint') }}</p>
    </div>
  </div>
</template>

<style scoped>
.channel-settings,
.channel-settings__filter {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.channel-settings__filter {
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.channel-settings__row {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.channel-settings__label {
  margin: 0;
  padding: 0;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.channel-settings__select {
  min-height: var(--size-touch);
  max-width: 100%;
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.channel-settings__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.channel-settings__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.channel-settings__kinds {
  display: flex;
  flex-wrap: wrap;
  gap: 0 var(--space-4);
  min-width: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.channel-settings__kinds legend {
  width: 100%;
}

.channel-settings__check {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  cursor: pointer;
}
</style>
