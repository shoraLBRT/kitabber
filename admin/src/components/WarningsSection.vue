<script setup lang="ts">
// «Предупреждения» (#187, ADR-0198): a platform moderator puts a warning with an explanation over a post by its link —
// the site shows «Предупреждение от модерации» with the explanation above the post, on its page and on its feed card.
// Warning a post again replaces its explanation. The list shows the warned posts, newest warning first, each with its
// explanation and a button that takes the warning off; every change goes to the journal.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import { postIdOf } from '../api/legal-blocks'
import {
  refusalText,
  setWarning,
  warnedPosts,
  warningMaxLength,
  warningProblems,
  type WarnedPost,
} from '../api/warnings'

const props = defineProps<{ api: ApiClient }>()

const posts = ref<WarnedPost[] | undefined>()
const problem = ref('')
const post = ref('')
const text = ref('')
const errors = ref<{ post?: string; text?: string }>({})
const message = ref('')
const failed = ref(false)
const busy = ref(false)

const left = computed(() => warningMaxLength - text.value.trim().length)

const at = (value: string) =>
  new Date(value).toLocaleString('ru-RU', {
    dateStyle: 'short',
    timeStyle: 'short',
    timeZone: 'Europe/Moscow',
  })
const titleOf = (p: WarnedPost) => p.title ?? `пост ${p.id.slice(0, 8)}`

function say(words: string, isError = false) {
  message.value = words
  failed.value = isError
}

async function load() {
  const result = await warnedPosts(props.api)
  if (!result.ok) {
    problem.value = refusalText(result.code, 'Список не загрузился.')
    posts.value = []
    return
  }
  problem.value = ''
  posts.value = result.value
}

async function act(postId: string, warning: string | null): Promise<boolean> {
  busy.value = true
  const result = await setWarning(props.api, postId, warning)
  busy.value = false
  if (!result.ok) {
    say(refusalText(result.code, result.message), true)
    return false
  }
  say(warning === null ? 'Предупреждение снято.' : 'Предупреждение поставлено.')
  await load()
  return true
}

async function submit() {
  errors.value = warningProblems(post.value, text.value)
  if (errors.value.post || errors.value.text) return
  if (await act(postIdOf(post.value)!, text.value)) {
    post.value = ''
    text.value = ''
  }
}

onMounted(load)
</script>

<template>
  <div class="warnings">
    <form class="warnings__form" aria-label="Предупреждение от модерации" novalidate @submit.prevent="submit">
      <label class="warnings__field">
        <span class="warnings__label">Пост</span>
        <input
          v-model="post"
          class="warnings__input"
          type="text"
          placeholder="Ссылка на пост или его идентификатор"
          :aria-invalid="errors.post ? 'true' : undefined"
        />
      </label>
      <p v-if="errors.post" class="warnings__error">{{ errors.post }}</p>
      <label class="warnings__field">
        <span class="warnings__label">Пояснение для читателей</span>
        <textarea
          v-model="text"
          class="warnings__input warnings__textarea"
          rows="4"
          placeholder="Что не так с постом: читатели увидят это над ним"
          :aria-invalid="errors.text ? 'true' : undefined"
        />
      </label>
      <p class="warnings__muted warnings__hint" data-testid="warning-left">Осталось символов: {{ left }}</p>
      <p v-if="errors.text" class="warnings__error">{{ errors.text }}</p>
      <div>
        <button type="submit" class="warnings__button" :disabled="busy">Поставить предупреждение</button>
      </div>
    </form>
    <p v-if="message" class="warnings__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>

    <h2 class="warnings__subtitle">Посты с предупреждением</h2>
    <p v-if="posts === undefined" class="warnings__muted">Загружаем…</p>
    <p v-else-if="problem" class="warnings__muted" role="alert">{{ problem }}</p>
    <p v-else-if="posts.length === 0" class="warnings__muted">Предупреждений нет.</p>
    <ul v-else class="warnings__list" data-testid="warned-posts">
      <li v-for="p in posts" :key="p.id" class="warnings__entry" :data-post="p.id">
        <div class="warnings__head">
          <span class="warnings__title">{{ titleOf(p) }}</span>
          <time class="warnings__muted" :datetime="p.warnedAt">{{ at(p.warnedAt) }}</time>
          <span v-if="!p.published" class="warnings__muted">не опубликован</span>
        </div>
        <p class="warnings__text" data-testid="warned-text">{{ p.warning }}</p>
        <button
          type="button"
          class="warnings__button"
          :disabled="busy"
          :aria-label="`Снять предупреждение: ${titleOf(p)}`"
          @click="act(p.id, null)"
        >
          Снять предупреждение
        </button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.warnings {
  max-width: var(--size-measure);
}

.warnings__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.warnings__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.warnings__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.warnings__input {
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

.warnings__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.warnings__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.warnings__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.warnings__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

.warnings__message {
  margin: var(--space-4) 0 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.warnings__message[role='alert'] {
  color: var(--color-danger);
}

.warnings__subtitle {
  margin: var(--space-5) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.warnings__muted {
  color: var(--color-muted);
}

.warnings__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.warnings__entry {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: center;
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.warnings__title {
  font-weight: var(--font-weight-medium, 500);
}

.warnings__textarea {
  min-height: calc(var(--size-touch) * 2);
  padding: var(--space-2) var(--space-3);
  resize: vertical;
}

.warnings__hint {
  margin: 0;
  font-size: var(--font-size-sm);
}

.warnings__head {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: baseline;
  flex-basis: 100%;
}

.warnings__text {
  flex-basis: 100%;
  margin: 0;
  white-space: pre-line;
}
</style>
