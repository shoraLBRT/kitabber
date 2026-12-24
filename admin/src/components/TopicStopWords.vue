<script setup lang="ts">
// The stop list of topic names and addresses in «Справочники» (#544, ADR-0176): the words with adding (checked roughly
// here, finally by the API) and removing (asked once more). An edit holds for the names chosen after it.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  addStopWord,
  removeStopWord,
  stopWords,
  wordMaxLength,
  wordProblem,
  type StopWord,
} from '../api/stop-words'
import { when } from '../people'

const props = defineProps<{ api: ApiClient }>()

const words = ref<StopWord[] | undefined>()
const problem = ref('')
const value = ref('')
const touched = ref(false)
const message = ref('')
const failed = ref(false)
const busy = ref(false)
const removing = ref<string | null>(null)

const invalid = computed(() => (touched.value ? wordProblem(value.value) : null))

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

async function load() {
  const result = await stopWords(props.api)
  problem.value = result.ok
    ? ''
    : result.code === '403'
      ? 'Стоп-лист ведёт только администратор.'
      : 'Стоп-лист не загрузился.'
  words.value = result.ok ? result.value : []
}

async function add() {
  touched.value = true
  if (wordProblem(value.value)) return
  busy.value = true
  const result = await addStopWord(props.api, value.value)
  busy.value = false
  if (!result.ok) {
    say(
      result.code === 'blogs.stop_word_exists'
        ? 'Это слово уже в списке.'
        : (result.message ?? 'Слово не добавилось.'),
      true,
    )
    return
  }
  words.value = [...(words.value ?? []), result.value].sort((a, b) => (a.word < b.word ? -1 : 1))
  value.value = ''
  touched.value = false
  say(`«${result.value.word}» добавлено.`)
}

async function remove(word: string) {
  busy.value = true
  const result = await removeStopWord(props.api, word)
  busy.value = false
  removing.value = null
  if (!result.ok && result.code !== 'blogs.stop_word_not_found') {
    say('Слово не удалилось.', true)
    return
  }
  words.value = (words.value ?? []).filter((w) => w.word !== word)
  say(`«${word}» удалено.`)
}

onMounted(load)
</script>

<template>
  <section class="stop-words" aria-labelledby="stop-words-title" data-testid="topic-stop-words">
    <h2 id="stop-words-title" class="stop-words__subtitle">Стоп-лист названий и адресов тем</h2>
    <p class="stop-words__muted">
      Название темы, адрес темы и никнейм блога не принимаются, если в них есть слово, которое начинается с
      записи списка. Правка действует сразу и только на новые названия и адреса: уже созданные темы и блоги не
      меняются.
    </p>
    <p v-if="words === undefined" class="stop-words__muted">Загружаем…</p>
    <p v-else-if="problem" class="stop-words__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <p v-if="message" class="stop-words__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>
      <form class="stop-words__add" novalidate @submit.prevent="add">
        <label class="stop-words__label" for="stop-word">Новое слово</label>
        <div class="stop-words__row">
          <input
            id="stop-word"
            v-model="value"
            class="stop-words__input"
            type="text"
            autocomplete="off"
            :maxlength="wordMaxLength"
            :aria-invalid="invalid ? 'true' : undefined"
            aria-describedby="stop-word-hint"
            @blur="touched = value.length > 0"
          />
          <button type="submit" class="stop-words__button" :disabled="busy">Добавить</button>
        </div>
        <p id="stop-word-hint" class="stop-words__hint" :class="{ 'stop-words__hint--error': invalid }">
          {{
            invalid ?? 'Слово или его начало: «админ» закроет и «администрация». Регистр не важен, ё — как е.'
          }}
        </p>
      </form>
      <p v-if="words.length === 0" class="stop-words__muted">
        Список пуст: ограничений нет, кроме адресов страниц сайта.
      </p>
      <ul v-else class="stop-words__entries">
        <li v-for="w in words" :key="w.word" class="stop-words__entry">
          <span class="stop-words__value">
            <span>{{ w.word }}</span>
            <time class="stop-words__time" :datetime="w.addedAt">{{ when(w.addedAt) }}</time>
          </span>
          <span v-if="removing === w.word" class="stop-words__confirm">
            <button
              type="button"
              class="stop-words__button stop-words__button--danger"
              :disabled="busy"
              :aria-label="`Да, удалить «${w.word}»`"
              @click="remove(w.word)"
            >
              Да, удалить
            </button>
            <button type="button" class="stop-words__button" :disabled="busy" @click="removing = null">
              Отмена
            </button>
          </span>
          <button
            v-else
            type="button"
            class="stop-words__button"
            :aria-label="`Удалить «${w.word}»`"
            @click="removing = w.word"
          >
            Удалить
          </button>
        </li>
      </ul>
    </template>
  </section>
</template>

<style scoped>
.stop-words__subtitle {
  margin: var(--space-4) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.stop-words__muted {
  color: var(--color-muted);
}

.stop-words__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.stop-words__message[role='alert'],
.stop-words__hint--error {
  color: var(--color-danger);
}

.stop-words__add {
  margin-bottom: var(--space-4);
}

.stop-words__label {
  display: block;
  margin-bottom: var(--space-1);
}

.stop-words__row,
.stop-words__confirm {
  display: flex;
  gap: var(--space-2);
}

.stop-words__input {
  flex: 1;
  min-width: 0;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.stop-words__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.stop-words__hint {
  margin: var(--space-1) 0 0;
  font-size: var(--font-size-sm);
}

.stop-words__hint:not(.stop-words__hint--error) {
  color: var(--color-muted);
}

.stop-words__entries {
  margin: 0 0 var(--space-5);
  padding: 0;
  list-style: none;
}

.stop-words__entry {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--space-2) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.stop-words__value {
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow-wrap: anywhere;
}

.stop-words__time {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.stop-words__button {
  flex: none;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.stop-words__button--danger {
  border-color: var(--color-danger);
  color: var(--color-danger);
}

.stop-words__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
