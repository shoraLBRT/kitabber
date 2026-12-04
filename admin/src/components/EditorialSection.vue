<script setup lang="ts">
// «Редакция» (#183, ADR-0194): the editorial staff marks posts as materials of the platform and pins one post at the
// top of the site's main feeds until the pin is taken off; a new pin replaces the previous one. The list shows the
// pinned post first, then the marked ones; every action goes to the journal. The site's widget «Материалы редакции»
// above the main feeds (E08-11, ADR-0196) shows the latest published materials, so marking a post here puts it there and
// taking the mark off takes it out; the list says which materials the widget shows now.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import { postIdOf } from '../api/legal-blocks'
import {
  editorialPosts,
  postProblem,
  refusalText,
  setEditorial,
  type EditorialAction,
  type EditorialPost,
} from '../api/editorial'

const props = defineProps<{ api: ApiClient }>()

const posts = ref<EditorialPost[] | undefined>()
const problem = ref('')
const post = ref('')
const error = ref('')
const message = ref('')
const failed = ref(false)
const busy = ref(false)

const pinned = computed(() => posts.value?.find((p) => p.homePinnedAt) ?? null)
const marked = computed(() => (posts.value ?? []).filter((p) => p.editorialAt))
// The materials the site's widget shows: the latest marked published ones, as the API orders them (ADR-0196).
const widgetShown = 5
const inWidget = computed(
  () =>
    new Set(
      marked.value
        .filter((p) => p.published)
        .slice(0, widgetShown)
        .map((p) => p.id),
    ),
)

const at = (value: string) =>
  new Date(value).toLocaleString('ru-RU', {
    dateStyle: 'short',
    timeStyle: 'short',
    timeZone: 'Europe/Moscow',
  })
const titleOf = (p: EditorialPost) => p.title ?? `пост ${p.id.slice(0, 8)}`

function say(text: string, isError = false) {
  message.value = text
  failed.value = isError
}

async function load() {
  const result = await editorialPosts(props.api)
  if (!result.ok) {
    problem.value = refusalText(result.code, 'Список не загрузился.')
    posts.value = []
    return
  }
  problem.value = ''
  posts.value = result.value
}

const done: Record<EditorialAction, Record<'on' | 'off', string>> = {
  mark: { on: 'Пост отмечен как материал редакции.', off: 'Пометка редакции снята.' },
  pin: { on: 'Пост закреплён вверху главной.', off: 'Пост откреплён с главной.' },
}

async function act(action: EditorialAction, postId: string, on: boolean): Promise<boolean> {
  busy.value = true
  const result = await setEditorial(props.api, action, postId, on)
  busy.value = false
  if (!result.ok) {
    say(refusalText(result.code, result.message), true)
    return false
  }
  say(done[action][on ? 'on' : 'off'])
  await load()
  return true
}

async function submit(action: EditorialAction) {
  error.value = postProblem(post.value) ?? ''
  if (error.value) return
  if (await act(action, postIdOf(post.value)!, true)) post.value = ''
}

onMounted(load)
</script>

<template>
  <div class="editorial">
    <form class="editorial__form" aria-label="Материал редакции" novalidate @submit.prevent="submit('mark')">
      <label class="editorial__field">
        <span class="editorial__label">Пост</span>
        <input
          v-model="post"
          class="editorial__input"
          type="text"
          placeholder="Ссылка на пост или его идентификатор"
          :aria-invalid="error ? 'true' : undefined"
        />
      </label>
      <p v-if="error" class="editorial__error">{{ error }}</p>
      <div class="editorial__actions">
        <button type="submit" class="editorial__button" :disabled="busy">
          Отметить как материал редакции
        </button>
        <button type="button" class="editorial__button" :disabled="busy" @click="submit('pin')">
          Закрепить на главной
        </button>
      </div>
    </form>
    <p v-if="message" class="editorial__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>

    <p v-if="posts === undefined" class="editorial__muted">Загружаем…</p>
    <p v-else-if="problem" class="editorial__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <h2 class="editorial__subtitle">Закреплено на главной</h2>
      <div v-if="pinned" class="editorial__entry" data-testid="editorial-pinned" :data-post="pinned.id">
        <span class="editorial__title">{{ titleOf(pinned) }}</span>
        <time class="editorial__muted" :datetime="pinned.homePinnedAt!">{{ at(pinned.homePinnedAt!) }}</time>
        <span v-if="!pinned.published" class="editorial__muted">снят с публикации — на главной не виден</span>
        <button
          type="button"
          class="editorial__button"
          :disabled="busy"
          @click="act('pin', pinned.id, false)"
        >
          Открепить
        </button>
      </div>
      <p v-else class="editorial__muted">Ничего не закреплено.</p>

      <h2 class="editorial__subtitle">Материалы редакции</h2>
      <p class="editorial__muted" data-testid="editorial-widget-hint">
        Пять последних опубликованных материалов сайт показывает в виджете «Материалы редакции» над
        «Популярным» и «Свежим». Без материалов виджета нет.
      </p>
      <p v-if="marked.length === 0" class="editorial__muted">Материалов редакции пока нет.</p>
      <ul v-else class="editorial__list" data-testid="editorial-posts">
        <li v-for="p in marked" :key="p.id" class="editorial__entry" :data-post="p.id">
          <span class="editorial__title">{{ titleOf(p) }}</span>
          <time class="editorial__muted" :datetime="p.editorialAt!">{{ at(p.editorialAt!) }}</time>
          <span v-if="!p.published" class="editorial__muted">черновик</span>
          <span v-if="inWidget.has(p.id)" class="editorial__muted" data-testid="editorial-in-widget"
            >в виджете на сайте</span
          >
          <button
            type="button"
            class="editorial__button"
            :disabled="busy"
            :aria-label="`Снять пометку редакции: ${titleOf(p)}`"
            @click="act('mark', p.id, false)"
          >
            Снять пометку
          </button>
        </li>
      </ul>
    </template>
  </div>
</template>

<style scoped>
.editorial {
  max-width: var(--size-measure);
}

.editorial__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.editorial__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.editorial__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.editorial__input {
  box-sizing: border-box;
  width: 100%;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.editorial__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.editorial__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.editorial__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.editorial__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.editorial__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

.editorial__message {
  margin: var(--space-4) 0 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.editorial__message[role='alert'] {
  color: var(--color-danger);
}

.editorial__subtitle {
  margin: var(--space-5) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.editorial__muted {
  color: var(--color-muted);
}

.editorial__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.editorial__entry {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: center;
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.editorial__title {
  font-weight: var(--font-weight-medium, 500);
}
</style>
