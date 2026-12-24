<script setup lang="ts">
// «Справочники» (#168, #544, ADR-0176): the directories an admin edits without a deploy (dictionaries.manage). The set
// of reactions (ADR-0095): the name, the place and whether a reaction is offered; the codes come with their pictures in
// the code. A change shows on the site at once. The stop list of topic names is `TopicStopWords`. The other directories
// are listed with where they live.
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  reactionMaxPosition,
  reactionProblems,
  reactionSet,
  reactionTitleMaxLength,
  updateReaction,
  type ReactionEntry,
} from '../api/topics'
import TopicStopWords from './TopicStopWords.vue'

const props = defineProps<{ api: ApiClient }>()

type Draft = { title: string; position: number; enabled: boolean }

const entries = ref<ReactionEntry[] | undefined>()
const drafts = ref<Record<string, Draft>>({})
const errors = ref<Record<string, Record<string, string>>>({})
const problem = ref('')
const message = ref('')
const failed = ref(false)
const busy = ref<string | null>(null)

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

function draftOf(e: ReactionEntry): Draft {
  return { title: e.title, position: e.position, enabled: e.enabled }
}

async function load() {
  const result = await reactionSet(props.api)
  if (!result.ok) {
    problem.value =
      result.code === '403' ? 'Справочники ведёт только администратор.' : 'Справочник не загрузился.'
    entries.value = []
    return
  }
  problem.value = ''
  entries.value = result.value
  drafts.value = Object.fromEntries(result.value.map((e) => [e.code, draftOf(e)]))
}

async function save(code: string) {
  const draft = drafts.value[code]
  if (!draft) return
  const found = reactionProblems(draft.title, Number(draft.position))
  errors.value = { ...errors.value, [code]: found }
  if (Object.keys(found).length > 0) return
  busy.value = code
  const result = await updateReaction(props.api, code, { ...draft, position: Number(draft.position) })
  busy.value = null
  if (!result.ok) {
    say(
      result.code === 'reactions.set_last_enabled'
        ? 'Хотя бы одна реакция должна предлагаться.'
        : (result.message ?? 'Реакция не сохранилась.'),
      true,
    )
    return
  }
  entries.value = (entries.value ?? [])
    .map((e) => (e.code === code ? result.value : e))
    .sort((a, b) => a.position - b.position || a.code.localeCompare(b.code))
  drafts.value = { ...drafts.value, [code]: draftOf(result.value) }
  say(`«${result.value.title}» сохранена.`)
}

onMounted(load)
</script>

<template>
  <div class="dictionaries">
    <h2 class="dictionaries__subtitle">Реакции</h2>
    <p class="dictionaries__muted">
      Название, место и показ реакции меняются сразу на сайте. Выключенная реакция остаётся там, где её уже
      поставили.
    </p>
    <p v-if="entries === undefined" class="dictionaries__muted">Загружаем…</p>
    <p v-else-if="problem" class="dictionaries__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <p v-if="message" class="dictionaries__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>
      <ul class="dictionaries__list" data-testid="reaction-set">
        <li v-for="e in entries" :key="e.code" class="dictionaries__entry" :data-code="e.code">
          <form v-if="drafts[e.code]" class="dictionaries__form" novalidate @submit.prevent="save(e.code)">
            <span class="dictionaries__code"
              >{{ e.code }}<span v-if="!e.hasPicture"> · нет картинки</span></span
            >
            <label class="dictionaries__field">
              <span class="dictionaries__label">Название</span>
              <input
                v-model="drafts[e.code]!.title"
                class="dictionaries__input"
                type="text"
                :maxlength="reactionTitleMaxLength"
                :aria-invalid="errors[e.code]?.title ? 'true' : undefined"
              />
            </label>
            <label class="dictionaries__field dictionaries__field--narrow">
              <span class="dictionaries__label">Место</span>
              <input
                v-model.number="drafts[e.code]!.position"
                class="dictionaries__input"
                type="number"
                min="1"
                :max="reactionMaxPosition"
                :aria-invalid="errors[e.code]?.position ? 'true' : undefined"
              />
            </label>
            <label class="dictionaries__check">
              <input v-model="drafts[e.code]!.enabled" type="checkbox" />
              Предлагать
            </label>
            <button
              type="submit"
              class="dictionaries__button"
              :disabled="busy === e.code"
              :aria-label="`Сохранить «${e.code}»`"
            >
              Сохранить
            </button>
            <p v-for="text in Object.values(errors[e.code] ?? {})" :key="text" class="dictionaries__error">
              {{ text }}
            </p>
          </form>
        </li>
      </ul>
    </template>
    <TopicStopWords :api="api" />
    <h2 class="dictionaries__subtitle">Другие справочники</h2>
    <ul class="dictionaries__muted">
      <li>Стоп-слова и домены антиспама — в разделе «Антиспам».</li>
      <li>Причины жалоб и санкций появятся вместе с правилами сообщества.</li>
    </ul>
  </div>
</template>

<style scoped>
.dictionaries {
  max-width: var(--size-measure);
}

.dictionaries__muted {
  color: var(--color-muted);
}

.dictionaries__subtitle {
  margin: var(--space-4) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.dictionaries__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.dictionaries__message[role='alert'],
.dictionaries__error {
  color: var(--color-danger);
}

.dictionaries__list {
  margin: 0 0 var(--space-5);
  padding: 0;
  list-style: none;
}

.dictionaries__entry {
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.dictionaries__form {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: flex-end;
}

.dictionaries__code {
  width: 100%;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.dictionaries__field {
  display: flex;
  flex: 1 1 12rem;
  flex-direction: column;
  min-width: 0;
}

.dictionaries__field--narrow {
  flex: 0 0 5rem;
}

.dictionaries__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.dictionaries__input {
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

.dictionaries__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.dictionaries__check {
  display: inline-flex;
  gap: var(--space-2);
  align-items: center;
  min-height: var(--size-touch);
}

.dictionaries__error {
  width: 100%;
  margin: 0;
  font-size: var(--font-size-sm);
}

.dictionaries__button {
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

.dictionaries__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
