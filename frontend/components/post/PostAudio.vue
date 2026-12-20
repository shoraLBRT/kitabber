<script setup lang="ts">
// The reading of a long post aloud (E17-12, ADR-0272), above its text: «Послушать пост», the browser's own player and
// the mark «Озвучено автоматически», so a listener never takes the voice for the author's. The player never starts by
// itself and downloads nothing until it is played (`preload="none"`); the browser's controls work from the keyboard.
// Read in the browser once the page shows, so a page render never waits on it. A reader sees only a ready player —
// nothing while it is read, is missing or the post is short — and a quiet failure with «Повторить». Its author also sees
// that it is being made, that it failed and that it is off, and turns it off («Отключить», hidden at once) or on.
import { computed, inject, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { audioShown, postAudioApi, type PostAudioApi, type PostAudioState } from '../../api/post-audio'
import { apiBaseKey } from '../../utils/post-blocks'
import { t } from '../../i18n'

const props = defineProps<{
  postId: string
  /** The title of the post, for the player's accessible name. */
  title?: string | null
  /** The calls; the site's server makes them by default. */
  api?: PostAudioApi
  /** The state as given, for the component tests; the block reads it itself otherwise. */
  shownState?: PostAudioState
}>()

const apiBase = inject(apiBaseKey, '')
const calls = props.api ?? postAudioApi()
const read = ref<PostAudioState>({ status: 'loading' })
const state = computed(() => props.shownState ?? read.value)
const switching = ref(false)
const switchFailed = ref(false)

async function load() {
  read.value = { status: 'loading' }
  const audio = await calls.load(props.postId)
  read.value = audio ? { status: 'found', audio } : { status: 'error' }
}

async function toggle(enabled: boolean) {
  switching.value = true
  switchFailed.value = false
  const audio = await calls.switch(props.postId, enabled)
  switching.value = false
  if (audio) read.value = { status: 'found', audio }
  else switchFailed.value = true
}

onMounted(() => {
  if (!props.shownState) void load()
})

const found = computed(() => (state.value.status === 'found' ? state.value.audio : null))
const playerLabel = computed(() =>
  props.title ? t('postAudio.playerOf', { title: props.title }) : t('postAudio.player'),
)
</script>

<template>
  <div
    v-if="state.status === 'loading'"
    class="audio__loading"
    aria-busy="true"
    data-testid="post-audio-loading"
  >
    <span class="visually-hidden" role="status">{{ t('postAudio.loading') }}</span>
  </div>

  <p v-else-if="state.status === 'error'" class="audio__status audio__muted" data-testid="post-audio-error">
    {{ t('postAudio.loadFailed') }}
    <UiButton variant="ghost" size="sm" @click="load()">{{ t('common.retry') }}</UiButton>
  </p>

  <section
    v-else-if="found && audioShown(found)"
    class="audio"
    aria-labelledby="post-audio-title"
    :data-state="found.state"
    data-testid="post-audio"
  >
    <h2 id="post-audio-title" class="audio__title">{{ t('postAudio.title') }}</h2>
    <audio
      v-if="found.state === 'ready' && found.url"
      class="audio__player"
      controls
      preload="none"
      :src="apiBase + found.url"
      :aria-label="playerLabel"
      data-testid="post-audio-player"
    ></audio>
    <p v-else-if="found.state === 'pending'" class="audio__muted" data-testid="post-audio-pending">
      {{ t('postAudio.pending') }}
    </p>
    <p v-else-if="found.state === 'failed'" class="audio__muted" data-testid="post-audio-failed">
      {{ t('postAudio.failed') }}
    </p>
    <p v-else-if="found.state === 'off'" class="audio__muted" data-testid="post-audio-off">
      {{ t('postAudio.off') }}
    </p>
    <footer class="audio__footer">
      <p v-if="found.state !== 'off'" class="audio__mark" data-testid="post-audio-mark">
        {{ t('postAudio.automatic') }}
      </p>
      <UiButton
        v-if="found.manageable"
        variant="ghost"
        size="sm"
        :busy="switching"
        :disabled="switching"
        data-testid="post-audio-switch"
        @click="toggle(!found.enabled)"
      >
        {{ found.enabled ? t('postAudio.disable') : t('postAudio.enable') }}
      </UiButton>
    </footer>
    <p v-if="switchFailed" class="audio__muted" role="alert" data-testid="post-audio-switch-failed">
      {{ t('postAudio.switchFailed') }}
    </p>
  </section>
</template>

<style scoped>
.audio {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0 0 var(--space-4);
  padding: var(--space-3) var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.audio__title {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.audio__player {
  display: block;
  width: 100%;
  min-width: 0;
}

.audio__footer {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  align-items: center;
  justify-content: space-between;
}

.audio__mark,
.audio__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* Out of the flow: in it, the empty status would keep a gap of the post's column, and the text would jump up when
  there is nothing to show, as in most posts (#735). */
.audio__loading {
  position: absolute;
}

.audio__status {
  margin: 0 0 var(--space-2);
}
</style>
