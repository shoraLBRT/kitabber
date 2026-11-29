<script setup lang="ts">
// The GIF picker (E06-11, ADR-0162): a dialog — a bottom sheet on a phone — with two tabs. «Поиск» shows the trending
// GIFs until something is typed, then the search, a page more under «Ещё»; «Избранное» shows the person's kept GIFs.
// Every preview comes from our API (gifPreviewPath), never from the provider. The star keeps a GIF or removes it; a
// press on a GIF picks it, and the form attaches it as a picture (the API copies it into the storage).
import { computed, inject, ref, watch } from 'vue'
import { Star } from 'lucide-vue-next'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import UiState from '../ui/UiState.vue'
import UiTabs from '../ui/UiTabs.vue'
import { gifPreviewPath, type GifPage, type GifView } from '../../api/gifs'
import type { GifOperations } from '../../utils/gifs'
import { apiBaseKey } from '../../utils/post-blocks'
import { t } from '../../i18n'

const props = defineProps<{ gifs: GifOperations }>()
const emit = defineEmits<{ pick: [gif: GifView] }>()
const open = defineModel<boolean>('open', { default: false })

const apiBase = inject(apiBaseKey, '')
const tab = ref('search')
const query = ref('')
const items = ref<GifView[]>([])
const next = ref<string | null>(null)
const state = ref<'loading' | 'found' | 'error'>('loading')
const loadingMore = ref(false)
const favourites = ref<GifView[]>([])
const favouritesState = ref<'loading' | 'found' | 'error'>('loading')
const notice = ref('')
let asked = 0
let typing: ReturnType<typeof setTimeout> | undefined

const tabs = computed(() => [
  { id: 'search', label: t('gifs.search') },
  { id: 'favourites', label: t('gifs.favourites') },
])

const previewOf = (gif: GifView) => apiBase + gifPreviewPath(gif.ref)

function failed(page: GifPage): boolean {
  return page.status !== 'found'
}

async function load(more = false) {
  const ask = ++asked
  if (more) loadingMore.value = true
  else state.value = 'loading'
  const page = await props.gifs.search(query.value, more ? next.value : null)
  if (ask !== asked) return
  loadingMore.value = false
  if (failed(page) || page.status !== 'found') {
    if (!more) state.value = 'error'
    else notice.value = t('gifs.failed')
    return
  }
  items.value = more ? [...items.value, ...page.items] : page.items
  next.value = page.next
  state.value = 'found'
}

async function loadFavourites() {
  favouritesState.value = 'loading'
  const page = await props.gifs.favourites()
  if (page.status !== 'found') {
    favouritesState.value = 'error'
    return
  }
  favourites.value = page.items
  favouritesState.value = 'found'
}

function onInput() {
  clearTimeout(typing)
  typing = setTimeout(() => void load(), 400)
}

function mark(gifId: string, favourite: boolean) {
  items.value = items.value.map((gif) => (gif.id === gifId ? { ...gif, favourite } : gif))
}

async function toggle(gif: GifView) {
  notice.value = ''
  if (gif.favourite) {
    const outcome = await props.gifs.drop(gif.id)
    if (outcome.status !== 'done') {
      notice.value = t('gifs.failed')
      return
    }
    mark(gif.id, false)
    favourites.value = favourites.value.filter((kept) => kept.id !== gif.id)
    return
  }
  const outcome = await props.gifs.keep(gif.ref)
  if (outcome.status !== 'done') {
    notice.value = outcome.status === 'full' ? t('gifs.full') : t('gifs.failed')
    return
  }
  mark(gif.id, true)
  favourites.value = [{ ...gif, favourite: true }, ...favourites.value.filter((kept) => kept.id !== gif.id)]
}

function pick(gif: GifView) {
  emit('pick', gif)
  open.value = false
}

watch(
  open,
  (now) => {
    if (!now) return
    notice.value = ''
    if (state.value !== 'found') void load()
  },
  { immediate: true },
)

watch(tab, (now) => {
  if (now === 'favourites') void loadFavourites()
})
</script>

<template>
  <UiModal v-model:open="open" :title="t('gifs.title')">
    <div class="gif-picker" data-testid="gif-picker">
      <UiTabs v-model="tab" :tabs="tabs" :label="t('gifs.title')">
        <template #search>
          <input
            v-model="query"
            type="search"
            class="gif-picker__query"
            :aria-label="t('gifs.query')"
            :placeholder="t('gifs.query')"
            maxlength="100"
            data-autofocus
            data-testid="gif-picker-query"
            @input="onInput"
          />
          <p v-if="state === 'loading'" class="gif-picker__note" role="status">{{ t('gifs.loading') }}</p>
          <UiState v-else-if="state === 'error'" tone="error" data-testid="gif-picker-error">
            {{ t('gifs.failed') }}
            <template #actions>
              <UiButton size="sm" variant="secondary" data-testid="gif-picker-retry" @click="load()">{{
                t('common.retry')
              }}</UiButton>
            </template>
          </UiState>
          <UiState v-else-if="items.length === 0" data-testid="gif-picker-empty">{{
            t('gifs.nothing')
          }}</UiState>
          <template v-else>
            <ul class="gif-picker__grid" data-testid="gif-picker-results">
              <li v-for="gif in items" :key="gif.id" class="gif-picker__item" data-testid="gif-picker-item">
                <button
                  type="button"
                  class="gif-picker__pick"
                  :aria-label="t('gifs.pick', { title: gif.title || gif.id })"
                  data-testid="gif-picker-pick"
                  @click="pick(gif)"
                >
                  <img :src="previewOf(gif)" alt="" class="gif-picker__preview" loading="lazy" />
                </button>
                <button
                  type="button"
                  class="gif-picker__star"
                  :aria-pressed="gif.favourite"
                  :aria-label="gif.favourite ? t('gifs.unkeep') : t('gifs.keep')"
                  data-testid="gif-picker-star"
                  @click="toggle(gif)"
                >
                  <Star :size="16" :fill="gif.favourite ? 'currentColor' : 'none'" aria-hidden="true" />
                </button>
              </li>
            </ul>
            <UiButton
              v-if="next"
              variant="ghost"
              size="sm"
              :disabled="loadingMore"
              data-testid="gif-picker-more"
              @click="load(true)"
              >{{ t('gifs.more') }}</UiButton
            >
          </template>
        </template>
        <template #favourites>
          <p v-if="favouritesState === 'loading'" class="gif-picker__note" role="status">
            {{ t('gifs.loading') }}
          </p>
          <UiState v-else-if="favouritesState === 'error'" tone="error">
            {{ t('gifs.failed') }}
            <template #actions>
              <UiButton size="sm" variant="secondary" @click="loadFavourites()">{{
                t('common.retry')
              }}</UiButton>
            </template>
          </UiState>
          <UiState v-else-if="favourites.length === 0" data-testid="gif-picker-favourites-empty">{{
            t('gifs.noFavourites')
          }}</UiState>
          <ul v-else class="gif-picker__grid" data-testid="gif-picker-favourites">
            <li
              v-for="gif in favourites"
              :key="gif.id"
              class="gif-picker__item"
              data-testid="gif-picker-favourite"
            >
              <button
                type="button"
                class="gif-picker__pick"
                :aria-label="t('gifs.pick', { title: gif.title || gif.id })"
                data-testid="gif-picker-pick"
                @click="pick(gif)"
              >
                <img :src="previewOf(gif)" alt="" class="gif-picker__preview" loading="lazy" />
              </button>
              <button
                type="button"
                class="gif-picker__star"
                aria-pressed="true"
                :aria-label="t('gifs.unkeep')"
                data-testid="gif-picker-star"
                @click="toggle(gif)"
              >
                <Star :size="16" fill="currentColor" aria-hidden="true" />
              </button>
            </li>
          </ul>
        </template>
      </UiTabs>
      <p v-if="notice" class="gif-picker__notice" role="alert" data-testid="gif-picker-notice">
        {{ notice }}
      </p>
      <p class="gif-picker__credit">{{ t('gifs.credit') }}</p>
    </div>
  </UiModal>
</template>

<style scoped>
.gif-picker {
  display: grid;
  gap: var(--space-3);
}

.gif-picker__query {
  width: 100%;
  margin-bottom: var(--space-3);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.gif-picker__grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: var(--space-2);
  margin: 0 0 var(--space-3);
  padding: 0;
  list-style: none;
}

.gif-picker__item {
  position: relative;
}

.gif-picker__pick {
  display: block;
  width: 100%;
  aspect-ratio: 1;
  margin: 0;
  padding: 0;
  overflow: hidden;
  border: 0;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  cursor: pointer;
}

.gif-picker__pick:focus-visible,
.gif-picker__star:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.gif-picker__preview {
  display: block;
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.gif-picker__star {
  position: absolute;
  top: var(--space-1);
  right: var(--space-1);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  padding: var(--space-1);
  border: 0;
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  cursor: pointer;
}

.gif-picker__star[aria-pressed='true'] {
  color: var(--color-accent);
}

.gif-picker__note,
.gif-picker__credit {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.gif-picker__notice {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
