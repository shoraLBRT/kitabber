<script setup lang="ts">
// «Анонсировать в Telegram» of the post's «…» menu (E19-19, FR-TG-8, docs/ui/post.md, ADR-0257): the author's channels
// with announcements on, where the post is announced already, and one action that announces it in every channel where
// it is not yet — the bot publishes the title, the start of the text and the link. A failed channel may be tried again;
// a refusal stays here in words.
import { computed, ref, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import { useToast } from '../../composables/useToast'
import {
  announceable,
  telegramAnnouncementApi,
  type TelegramAnnouncement,
  type TelegramAnnouncementApi,
} from '../../api/telegram-announcement'
import { channelName, problemCode } from '../../api/telegram-channels'
import { t } from '../../i18n'

const props = defineProps<{
  postId: string
  /** The announcements as the page read them; read again each time the dialog opens. */
  announcement?: TelegramAnnouncement | null
  /** The calls; the site's server makes them (api/telegram-announcement.ts). */
  api?: TelegramAnnouncementApi
}>()

const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ changed: [announcement: TelegramAnnouncement] }>()

const toast = useToast()
const calls = () => props.api ?? telegramAnnouncementApi()
const view = ref<TelegramAnnouncement | null>(props.announcement ?? null)
const state = ref<'loading' | 'ready' | 'error'>(props.announcement ? 'ready' : 'loading')
const error = ref('')
const busy = ref(false)

const channels = computed(() => view.value?.channels ?? [])
const canAnnounce = computed(() => Boolean(view.value?.announceable) && channels.value.some(announceable))
const retry = computed(() => channels.value.some((c) => c.status === 'failed'))

type Status = 'ready' | 'sending' | 'sent' | 'failed'
type Failure = 'no_access' | 'rejected' | 'off' | 'unavailable'
const statusText = (status: string) => t(`telegram.announce.status.${status as Status}`)
const failureText = (failure: string) => t(`telegram.announce.failure.${failure as Failure}`)

async function load() {
  if (!view.value) state.value = 'loading'
  const result = await calls().load(props.postId)
  if (result.status === 200 && result.body) {
    view.value = result.body as TelegramAnnouncement
    state.value = 'ready'
  } else if (!view.value) state.value = 'error'
}

watch(open, (opened) => {
  error.value = ''
  if (opened) void load()
})

async function submit() {
  if (busy.value || !canAnnounce.value) return
  busy.value = true
  error.value = ''
  const result = await calls().announce(props.postId)
  busy.value = false
  if (result.status === 202 && result.body) {
    view.value = result.body as TelegramAnnouncement
    emit('changed', view.value)
    toast.show(t('telegram.announce.done'), { tone: 'success' })
    return
  }
  const code = problemCode(result.body)
  error.value =
    code === 'post_not_announceable'
      ? t('telegram.announce.notAnnounceable')
      : code === 'nothing_to_announce'
        ? t('telegram.announce.nothing')
        : t('telegram.announce.failed')
}
</script>

<template>
  <UiModal v-model:open="open" :title="t('telegram.announce.title')">
    <div class="announce" data-testid="telegram-announce-dialog">
      <p class="announce__text">{{ t('telegram.announce.lead') }}</p>
      <p v-if="state === 'loading'" class="announce__muted" role="status">
        {{ t('telegram.announce.loading') }}
      </p>
      <p v-else-if="state === 'error'" role="alert" class="announce__error">
        {{ t('telegram.announce.loadFailed') }}
      </p>
      <p v-else-if="channels.length === 0" class="announce__muted" data-testid="telegram-announce-empty">
        {{ t('telegram.announce.empty') }}
        <NuxtLink to="/settings/telegram">{{ t('telegram.announce.settings') }}</NuxtLink>
      </p>
      <ul v-else class="announce__channels">
        <li
          v-for="channel in channels"
          :key="channel.channel"
          class="announce__channel"
          data-testid="telegram-announce-channel"
        >
          <span class="announce__name">{{ channelName(channel) }}</span>
          <span class="announce__status" :data-status="channel.status">
            {{ statusText(channel.status) }}
          </span>
          <a
            v-if="channel.messageUrl"
            :href="channel.messageUrl"
            target="_blank"
            rel="noopener noreferrer"
            class="announce__link"
            >{{ t('telegram.announce.message') }}</a
          >
          <span v-if="channel.failure" class="announce__failure">
            {{ failureText(channel.failure) }}
          </span>
        </li>
      </ul>
      <p v-if="error" role="alert" class="announce__error" data-testid="telegram-announce-error">
        {{ error }}
      </p>
    </div>
    <template #footer>
      <UiButton variant="secondary" @click="open = false">{{ t('common.close') }}</UiButton>
      <UiButton v-if="canAnnounce" :loading="busy" data-testid="telegram-announce-submit" @click="submit">{{
        retry ? t('telegram.announce.again') : t('telegram.announce.submit')
      }}</UiButton>
    </template>
  </UiModal>
</template>

<style scoped>
.announce {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.announce__text,
.announce__muted {
  margin: 0;
  overflow-wrap: anywhere;
}

.announce__muted {
  color: var(--color-muted);
}

.announce__channels {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.announce__channel {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-3);
  align-items: baseline;
}

.announce__name {
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.announce__status,
.announce__failure {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.announce__failure {
  flex-basis: 100%;
}

.announce__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
