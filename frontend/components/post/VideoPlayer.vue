<script setup lang="ts">
// The player of a video block (E06-07, #128, ADR-0137, docs/ui/post.md): the poster in a 16:9 frame with a play button
// until the video is first played; then the video with its controls — play and pause, sound, the progress (a slider
// that seeks), the time, the quality («Авто» and the qualities of the master playlist) and full screen. Every control
// is a button or a slider, so the keyboard reaches all of them; the quality menu is a menu of radio items (arrows,
// Escape). The master playlist is read when the video is first needed: a video still being processed (404) says so,
// and nothing else is loaded before. In a feed the page plays the most visible video muted while it is in view
// (composables/useVideoAutoplay.ts); a press on a video playing muted by itself turns its sound on.
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import { Maximize, Minimize, Pause, Play, Volume2, VolumeX } from 'lucide-vue-next'
import {
  autoplayAllowed,
  autoplaySetting,
  claimPlayback,
  reconsiderAutoplay,
  registerVideoPlayer,
} from '../../composables/useVideoAutoplay'
import { readVideoMaster } from '../../api/media'
import { attachVideoEngine, type VideoEngine } from '../../utils/video-engine'
import { formatVideoTime, parseMasterPlaylist, type VideoQuality } from '../../utils/video-player'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** The full address of the master playlist (videoMasterPath, ADR-0135). */
    master: string
    poster: string
    /** A video of a feed: it may play by itself, muted, while in view. */
    feed?: boolean
  }>(),
  { feed: false },
)

type State = 'idle' | 'loading' | 'ready' | 'processing' | 'error'

const root = ref<HTMLElement>()
const video = ref<HTMLVideoElement>()
const qualityButton = ref<HTMLButtonElement>()
const menu = ref<HTMLElement>()
const state = ref<State>('idle')
const started = ref(false)
const playing = ref(false)
const pending = ref(false)
const muted = ref(false)
const autoplayed = ref(false)
const held = ref(false)
const time = ref(0)
const duration = ref(0)
const qualities = ref<VideoQuality[]>([])
const quality = ref('auto')
const menuOpen = ref(false)
const fullscreen = ref(false)
// The setting is known only in the browser: until mounted, the page drawn by the server and hydrated says `pending`.
const mounted = ref(false)

let engine: VideoEngine | null = null
let preparing: Promise<boolean> | null = null
let unregister: (() => void) | null = null

const qualityLabel = computed(() => (quality.value === 'auto' ? t('post.videoQualityAuto') : quality.value))
/** `none` off a feed; in a feed `pending` until the account's setting is read, then `on` or `off`. */
const autoplayState = computed(() => {
  if (!props.feed) return 'none'
  if (!mounted.value || autoplaySetting.value === null) return 'pending'
  return autoplaySetting.value && autoplayAllowed() ? 'on' : 'off'
})

function fail(): void {
  state.value = 'error'
  playing.value = false
  pending.value = false
  reconsiderAutoplay()
}

/** Reads the master playlist and attaches it; false when the video cannot play (yet). */
function prepare(): Promise<boolean> {
  if (state.value === 'ready') return Promise.resolve(true)
  preparing ??= (async () => {
    state.value = 'loading'
    try {
      const text = await readVideoMaster(props.master)
      if (text === 'processing' || text === 'failed') {
        state.value = text === 'processing' ? 'processing' : 'error'
        return false
      }
      qualities.value = parseMasterPlaylist(text, props.master)
      engine?.destroy()
      engine = null
      if (qualities.value.length && video.value)
        engine = await attachVideoEngine(video.value, props.master, fail)
      state.value = engine ? 'ready' : 'error'
      return engine !== null
    } catch {
      state.value = 'error'
      return false
    } finally {
      preparing = null
    }
  })()
  return preparing
}

async function play(origin: 'person' | 'page'): Promise<void> {
  pending.value = true
  if (origin === 'person') {
    held.value = false
    autoplayed.value = false
    if (root.value) claimPlayback(root.value)
  } else {
    autoplayed.value = true
    muted.value = true
    if (video.value) video.value.muted = true
  }
  const ready = await prepare()
  if (!ready || !video.value) {
    pending.value = false
    reconsiderAutoplay()
    return
  }
  try {
    await video.value.play()
  } catch {
    // The browser refused (autoplay with sound, or a play cut short by a pause): the video stays paused.
  } finally {
    pending.value = false
  }
}

function pause(origin: 'person' | 'page'): void {
  pending.value = false
  if (origin === 'person') held.value = true
  video.value?.pause()
}

function toggle(): void {
  if (playing.value || pending.value) pause('person')
  else void play('person')
}

/** A press on the picture: the sound of a video playing muted by itself, otherwise play or pause. */
function onSurface(): void {
  if (playing.value && autoplayed.value && muted.value) {
    autoplayed.value = false
    setMuted(false)
    if (root.value) claimPlayback(root.value)
    return
  }
  toggle()
}

function setMuted(value: boolean): void {
  muted.value = value
  if (video.value) video.value.muted = value
  if (!value) autoplayed.value = false
}

function seek(event: Event): void {
  const to = Number((event.target as HTMLInputElement).value)
  if (video.value && Number.isFinite(to)) video.value.currentTime = to
  time.value = to
}

function choose(name: string): void {
  quality.value = name
  menuOpen.value = false
  engine?.setQuality(qualities.value.find((q) => q.name === name) ?? null)
  qualityButton.value?.focus()
}

function menuItems(): HTMLElement[] {
  return [...(menu.value?.querySelectorAll<HTMLElement>('[role="menuitemradio"]') ?? [])]
}

async function openMenu(): Promise<void> {
  menuOpen.value = !menuOpen.value
  if (!menuOpen.value) return
  await nextTick()
  const items = menuItems()
  ;(items.find((item) => item.getAttribute('aria-checked') === 'true') ?? items[0])?.focus()
}

function onMenuKey(event: KeyboardEvent): void {
  const items = menuItems()
  const at = items.indexOf(document.activeElement as HTMLElement)
  if (event.key === 'Escape') {
    event.preventDefault()
    menuOpen.value = false
    qualityButton.value?.focus()
  } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
    event.preventDefault()
    const step = event.key === 'ArrowDown' ? 1 : -1
    items[(at + step + items.length) % items.length]?.focus()
  } else if (event.key === 'Tab') {
    menuOpen.value = false
  }
}

function onOutside(event: PointerEvent): void {
  if (menuOpen.value && root.value && !root.value.contains(event.target as Node)) menuOpen.value = false
}

async function toggleFullscreen(): Promise<void> {
  const element = root.value
  if (!element) return
  if (document.fullscreenElement) {
    await document.exitFullscreen().catch(() => {})
  } else if (typeof element.requestFullscreen === 'function') {
    await element.requestFullscreen().catch(() => {})
  } else {
    // iPhone Safari has full screen only for the video itself.
    ;(
      video.value as (HTMLVideoElement & { webkitEnterFullscreen?: () => void }) | undefined
    )?.webkitEnterFullscreen?.()
  }
}

function onFullscreen(): void {
  fullscreen.value = document.fullscreenElement === root.value
}

function retry(): void {
  state.value = 'idle'
  void play('person')
}

onMounted(() => {
  mounted.value = true
  document.addEventListener('pointerdown', onOutside)
  document.addEventListener('fullscreenchange', onFullscreen)
  if (!root.value) return
  unregister = registerVideoPlayer(root.value, {
    view: () => ({
      feed: props.feed,
      playing: playing.value || pending.value,
      autoplayed: autoplayed.value,
      held: held.value,
      available: state.value !== 'processing' && state.value !== 'error',
    }),
    start: () => void play('page'),
    stop: () => {
      if (playing.value || pending.value) pause('page')
    },
    left: () => {
      held.value = false
    },
  })
})

onBeforeUnmount(() => {
  document.removeEventListener('pointerdown', onOutside)
  document.removeEventListener('fullscreenchange', onFullscreen)
  unregister?.()
  engine?.destroy()
})

defineExpose({ play, pause })
</script>

<template>
  <div
    ref="root"
    class="video-player"
    data-testid="video-player"
    :data-state="state"
    :data-playing="String(playing)"
    :data-muted="String(muted)"
    :data-quality="quality"
    :data-autoplay="autoplayState"
  >
    <video
      ref="video"
      class="video-player__video"
      data-testid="video-player-video"
      playsinline
      preload="none"
      :aria-label="t('post.video')"
      @click="onSurface"
      @play="((playing = true), (started = true))"
      @pause="playing = false"
      @ended="playing = false"
      @timeupdate="time = ($event.target as HTMLVideoElement).currentTime"
      @durationchange="duration = ($event.target as HTMLVideoElement).duration || 0"
      @volumechange="muted = ($event.target as HTMLVideoElement).muted"
    />
    <template v-if="!started">
      <img
        class="video-player__poster"
        data-testid="post-video-poster"
        :src="poster"
        alt=""
        loading="lazy"
        decoding="async"
      />
      <button
        v-if="state !== 'processing' && state !== 'error'"
        type="button"
        class="video-player__start"
        data-testid="video-player-start"
        :aria-label="t('post.videoPlay')"
        :aria-busy="state === 'loading'"
        @click="play('person')"
      >
        <Play class="video-player__start-icon" aria-hidden="true" />
      </button>
    </template>
    <p v-if="state === 'processing'" class="video-player__status" role="status">
      {{ t('post.videoNotReady') }}
    </p>
    <p v-else-if="state === 'error'" class="video-player__status" role="alert">
      {{ t('post.videoError') }}
      <button type="button" class="video-player__retry" @click="retry">{{ t('post.videoRetry') }}</button>
    </p>

    <div v-if="started" class="video-player__controls" data-testid="video-player-controls">
      <button
        type="button"
        class="video-player__button"
        data-testid="video-player-toggle"
        :aria-label="playing ? t('post.videoPause') : t('post.videoPlay')"
        @click="toggle"
      >
        <Pause v-if="playing" aria-hidden="true" />
        <Play v-else aria-hidden="true" />
      </button>
      <input
        class="video-player__seek"
        data-testid="video-player-seek"
        type="range"
        min="0"
        :max="duration || 0"
        step="0.1"
        :value="time"
        :aria-label="t('post.videoSeek')"
        :aria-valuetext="
          t('post.videoTime', { time: formatVideoTime(time), duration: formatVideoTime(duration) })
        "
        @input="seek"
      />
      <span class="video-player__time" aria-hidden="true">
        {{ formatVideoTime(time) }} / {{ formatVideoTime(duration) }}
      </span>
      <button
        type="button"
        class="video-player__button"
        data-testid="video-player-mute"
        :aria-label="muted ? t('post.videoUnmute') : t('post.videoMute')"
        @click="setMuted(!muted)"
      >
        <VolumeX v-if="muted" aria-hidden="true" />
        <Volume2 v-else aria-hidden="true" />
      </button>
      <div class="video-player__quality">
        <button
          ref="qualityButton"
          type="button"
          class="video-player__button video-player__button--text"
          data-testid="video-player-quality"
          aria-haspopup="menu"
          :aria-expanded="menuOpen"
          :aria-label="t('post.videoQualityLabel', { quality: qualityLabel })"
          @click="openMenu"
        >
          {{ qualityLabel }}
        </button>
        <ul
          v-if="menuOpen"
          ref="menu"
          class="video-player__menu"
          role="menu"
          data-testid="video-player-qualities"
          :aria-label="t('post.videoQuality')"
          @keydown="onMenuKey"
        >
          <li v-for="name in ['auto', ...qualities.map((q) => q.name)]" :key="name" role="none">
            <button
              type="button"
              class="video-player__menu-item"
              role="menuitemradio"
              :aria-checked="quality === name"
              @click="choose(name)"
            >
              {{ name === 'auto' ? t('post.videoQualityAuto') : name }}
            </button>
          </li>
        </ul>
      </div>
      <button
        type="button"
        class="video-player__button"
        data-testid="video-player-fullscreen"
        :aria-label="fullscreen ? t('post.videoExitFullscreen') : t('post.videoFullscreen')"
        @click="toggleFullscreen"
      >
        <Minimize v-if="fullscreen" aria-hidden="true" />
        <Maximize v-else aria-hidden="true" />
      </button>
    </div>
  </div>
</template>

<style scoped>
.video-player {
  position: relative;
  display: grid;
  place-items: center;
  aspect-ratio: 16 / 9;
  overflow: hidden;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-muted);
}

.video-player:fullscreen {
  aspect-ratio: auto;
  border-radius: 0;
  background: var(--color-background);
}

.video-player__video,
.video-player__poster {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: contain;
}

.video-player__poster {
  pointer-events: none;
}

.video-player__start {
  position: absolute;
  inset: 0;
  display: grid;
  place-items: center;
  border: 0;
  background: transparent;
  color: var(--color-muted);
  cursor: pointer;
}

.video-player__start-icon {
  width: var(--space-8);
  height: var(--space-8);
  padding: var(--space-2);
  border-radius: 50%;
  background: var(--color-surface);
  color: var(--color-text);
  box-shadow: 0 var(--space-0) var(--space-1) var(--color-shadow);
}

.video-player__start:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: calc(var(--size-focus-ring) * -2);
}

.video-player__status {
  position: relative;
  max-width: var(--size-menu);
  margin: 0;
  padding: var(--space-3);
  font-size: var(--font-size-sm);
  text-align: center;
}

.video-player__retry {
  display: block;
  margin: var(--space-2) auto 0;
  padding: var(--space-1) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.video-player__controls {
  position: absolute;
  inset: auto 0 0;
  display: flex;
  align-items: center;
  gap: var(--space-1);
  padding: var(--space-1) var(--space-2);
  background: var(--color-surface);
  color: var(--color-text);
}

.video-player__button {
  display: grid;
  flex: none;
  place-items: center;
  min-width: var(--size-touch);
  height: var(--size-touch);
  padding: 0 var(--space-1);
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: inherit;
  font: inherit;
  font-size: var(--font-size-sm);
  cursor: pointer;
}

.video-player__button:focus-visible,
.video-player__seek:focus-visible,
.video-player__menu-item:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.video-player__seek {
  flex: 1;
  min-width: 0;
  accent-color: var(--color-accent);
}

.video-player__time {
  flex: none;
  font-size: var(--font-size-sm);
  font-variant-numeric: tabular-nums;
}

.video-player__quality {
  position: relative;
}

.video-player__menu {
  position: absolute;
  right: 0;
  bottom: calc(100% + var(--space-1));
  min-width: var(--space-16);
  margin: 0;
  padding: var(--space-1);
  list-style: none;
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  box-shadow: 0 var(--space-1) var(--space-2) var(--color-shadow);
}

.video-player__menu-item {
  width: 100%;
  padding: var(--space-1) var(--space-2);
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: inherit;
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.video-player__menu-item[aria-checked='true'] {
  font-weight: var(--font-weight-bold);
  color: var(--color-accent);
}

@media (max-width: 639px) {
  .video-player__time {
    display: none;
  }
}
</style>
