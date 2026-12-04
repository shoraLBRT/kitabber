<script setup lang="ts">
// «Требования закона» (#179, ADR-0191): an admin blocks a post on a request of an authority or a court with its ground
// (who asked, the document) and lifts the block when the request is withdrawn. A blocked post answers 451 on the site
// with a placeholder that names who asked; the ground goes to the journal, and the author is told.
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  authorityMaxLength,
  block,
  blockProblems,
  documentMaxLength,
  emptyForm,
  legalBlocks,
  lift,
  noteMaxLength,
  refusalText,
  type LegalBlock,
} from '../api/legal-blocks'

const props = defineProps<{ api: ApiClient }>()

const blocks = ref<LegalBlock[] | undefined>()
const problem = ref('')
const form = ref(emptyForm())
const errors = ref<Record<string, string>>({})
const message = ref('')
const failed = ref(false)
const busy = ref(false)

const at = (value: string) =>
  new Date(value).toLocaleString('ru-RU', {
    dateStyle: 'short',
    timeStyle: 'short',
    timeZone: 'Europe/Moscow',
  })

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

async function load() {
  const result = await legalBlocks(props.api)
  if (!result.ok) {
    problem.value = refusalText(result.code, 'Список не загрузился.')
    blocks.value = []
    return
  }
  problem.value = ''
  blocks.value = result.value
}

async function submit() {
  errors.value = blockProblems(form.value)
  if (Object.keys(errors.value).length > 0) return
  busy.value = true
  const result = await block(props.api, form.value)
  busy.value = false
  if (!result.ok) {
    say(refusalText(result.code, result.message), true)
    return
  }
  blocks.value = [result.value, ...(blocks.value ?? [])]
  form.value = emptyForm()
  say('Пост скрыт: на сайте он отвечает заглушкой, основание записано в журнал.')
}

async function unblock(postId: string) {
  busy.value = true
  const result = await lift(props.api, postId)
  busy.value = false
  if (!result.ok) {
    say(refusalText(result.code, result.message), true)
    return
  }
  blocks.value = (blocks.value ?? []).filter((b) => b.postId !== postId)
  say('Блокировка снята: пост снова доступен.')
}

onMounted(load)
</script>

<template>
  <div class="legal">
    <form class="legal__form" aria-label="Скрыть пост по требованию" novalidate @submit.prevent="submit">
      <label class="legal__field">
        <span class="legal__label">Пост</span>
        <input
          v-model="form.post"
          class="legal__input"
          type="text"
          placeholder="Ссылка на пост или его идентификатор"
          :aria-invalid="errors.post ? 'true' : undefined"
        />
      </label>
      <label class="legal__field">
        <span class="legal__label">Кто требует</span>
        <input
          v-model="form.authority"
          class="legal__input"
          type="text"
          :maxlength="authorityMaxLength"
          :aria-invalid="errors.authority ? 'true' : undefined"
        />
      </label>
      <label class="legal__field">
        <span class="legal__label">Документ</span>
        <input
          v-model="form.document"
          class="legal__input"
          type="text"
          placeholder="Номер, дата, ссылка"
          :maxlength="documentMaxLength"
          :aria-invalid="errors.document ? 'true' : undefined"
        />
      </label>
      <label class="legal__field">
        <span class="legal__label">Слова автору</span>
        <textarea
          v-model="form.note"
          class="legal__input legal__input--area"
          rows="2"
          :maxlength="noteMaxLength"
          :aria-invalid="errors.note ? 'true' : undefined"
        ></textarea>
      </label>
      <p v-for="text in Object.values(errors)" :key="text" class="legal__error">{{ text }}</p>
      <button type="submit" class="legal__button" :disabled="busy">Скрыть пост</button>
    </form>
    <p v-if="message" class="legal__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>

    <h2 class="legal__subtitle">Скрытые посты</h2>
    <p v-if="blocks === undefined" class="legal__muted">Загружаем…</p>
    <p v-else-if="problem" class="legal__muted" role="alert">{{ problem }}</p>
    <p v-else-if="blocks.length === 0" class="legal__muted">Скрытых постов нет.</p>
    <ul v-else class="legal__list" data-testid="legal-blocks">
      <li v-for="b in blocks" :key="b.id" class="legal__entry" :data-post="b.postId">
        <span class="legal__post">пост {{ b.postId }}</span>
        <span>{{ b.authority }} · {{ b.document }}</span>
        <time class="legal__muted" :datetime="b.appliedAt">{{ at(b.appliedAt) }}</time>
        <button
          type="button"
          class="legal__button"
          :disabled="busy"
          :aria-label="`Снять блокировку поста ${b.postId.slice(0, 8)}`"
          @click="unblock(b.postId)"
        >
          Снять
        </button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.legal {
  max-width: var(--size-measure);
}

.legal__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.legal__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.legal__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.legal__input {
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

.legal__input--area {
  padding: var(--space-2) var(--space-3);
  resize: vertical;
}

.legal__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.legal__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.legal__button {
  align-self: flex-start;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.legal__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

.legal__message {
  margin: var(--space-4) 0 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.legal__message[role='alert'] {
  color: var(--color-danger);
}

.legal__subtitle {
  margin: var(--space-5) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.legal__muted {
  color: var(--color-muted);
}

.legal__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.legal__entry {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: center;
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.legal__post {
  font-size: var(--font-size-sm);
}
</style>
