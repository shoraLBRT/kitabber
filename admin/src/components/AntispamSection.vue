<script setup lang="ts">
// «Антиспам» (#537, ADR-0175): the lists of the antispam and of the vocabulary filter (antispam.manage, an admin's;
// ADR-0172, ADR-0173), a tab each: what a match does (reject, send to review hidden, or flag — publish and send to
// review, #540; the exceptions have no action), the entries with adding (checked roughly here, finally by the API) and
// removing (asked once more), and the built-in values, read-only. The lists are moderation data: obscene words appear in them by necessity.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  addEntry,
  antispamLists,
  entryMaxLength,
  entryProblem,
  hasAction,
  removeEntry,
  setAction,
  spamLists,
  type SpamAction,
  type SpamList,
} from '../api/antispam'
import { when } from '../people'

const props = defineProps<{ api: ApiClient }>()

const lists = ref<SpamList[] | undefined>()
const problem = ref('')
const tab = ref<string>(spamLists[0].list)
const value = ref('')
const touched = ref(false)
const message = ref('')
const failed = ref(false)
const busy = ref(false)
const removing = ref<string | null>(null)

const meta = computed(() => spamLists.find((l) => l.list === tab.value) ?? spamLists[0])
const current = computed(() => lists.value?.find((l) => l.list === tab.value))
const invalid = computed(() => (touched.value ? entryProblem(tab.value, value.value) : null))
const said: Record<SpamAction, string> = {
  reject: 'Совпадения теперь отклоняются.',
  review: 'Совпадения теперь уходят на проверку.',
  flag: 'Совпадения теперь публикуются и уходят на проверку.',
}
const actions: { action: SpamAction; title: string }[] = [
  { action: 'review', title: 'На проверку' },
  { action: 'flag', title: 'Помечать' },
  { action: 'reject', title: 'Отклонять' },
]

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

async function load() {
  const result = await antispamLists(props.api)
  if (!result.ok) {
    problem.value =
      result.code === '403' ? 'Списки антиспама ведёт только администратор.' : 'Списки не загрузились.'
    lists.value = []
    return
  }
  problem.value = ''
  lists.value = result.value
}

function choose(list: string) {
  tab.value = list
  value.value = ''
  touched.value = false
  removing.value = null
  say('')
}

async function add() {
  touched.value = true
  if (entryProblem(tab.value, value.value) || !current.value) return
  busy.value = true
  const result = await addEntry(props.api, tab.value, value.value)
  busy.value = false
  if (!result.ok) {
    say(
      result.code === 'moderation.spam_entry_exists'
        ? 'Это значение уже в списке.'
        : (result.message ?? 'Запись не добавилась.'),
      true,
    )
    return
  }
  current.value.entries = [result.value, ...current.value.entries]
  value.value = ''
  touched.value = false
  say(`«${result.value.value}» добавлено.`)
}

async function remove(id: string) {
  const list = current.value
  const entry = list?.entries.find((e) => e.id === id)
  if (!list || !entry) return
  busy.value = true
  const result = await removeEntry(props.api, list.list, id)
  busy.value = false
  removing.value = null
  if (!result.ok && result.code !== 'moderation.spam_entry_not_found') {
    say('Запись не удалилась.', true)
    return
  }
  list.entries = list.entries.filter((e) => e.id !== id)
  say(`«${entry.value}» удалено.`)
}

async function choosePolicy(action: SpamAction) {
  const list = current.value
  if (!list || list.action === action) return
  busy.value = true
  const result = await setAction(props.api, list.list, action)
  busy.value = false
  if (!result.ok) {
    say('Действие не сохранилось.', true)
    return
  }
  list.action = action
  say(said[action])
}

onMounted(load)
</script>

<template>
  <div class="antispam">
    <p class="antispam__warning" role="note">
      Списки — служебные данные модерации. В них по необходимости есть нецензурные слова и оскорбления; не
      копируйте их за пределы панели.
    </p>
    <p v-if="lists === undefined" class="antispam__muted">Загружаем…</p>
    <p v-else-if="problem" class="antispam__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <div class="antispam__tabs" role="tablist" aria-label="Списки антиспама">
        <button
          v-for="l in spamLists"
          :id="`list-${l.list}`"
          :key="l.list"
          type="button"
          role="tab"
          class="antispam__tab"
          :aria-selected="tab === l.list"
          :aria-controls="`panel-${l.list}`"
          @click="choose(l.list)"
        >
          {{ l.title }}
        </button>
      </div>

      <section
        v-if="current"
        :id="`panel-${current.list}`"
        role="tabpanel"
        :aria-labelledby="`list-${current.list}`"
        class="antispam__panel"
        :data-testid="`list-${current.list}`"
      >
        <p v-if="message" class="antispam__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>

        <fieldset v-if="hasAction(current.list)" class="antispam__policy">
          <legend class="antispam__legend">Что делать с совпадением</legend>
          <label v-for="a in actions" :key="a.action" class="antispam__radio">
            <input
              type="radio"
              :name="`action-${current.list}`"
              :value="a.action"
              :checked="current.action === a.action"
              :disabled="busy"
              @change="choosePolicy(a.action)"
            />
            {{ a.title }}
          </label>
        </fieldset>
        <p v-else class="antispam__muted">
          Исключения не имеют действия: слово из этого списка фильтр лексики пропускает.
        </p>

        <form class="antispam__add" novalidate @submit.prevent="add">
          <label class="antispam__label" :for="`entry-${current.list}`">Новая запись</label>
          <div class="antispam__row">
            <input
              :id="`entry-${current.list}`"
              v-model="value"
              class="antispam__input"
              type="text"
              autocomplete="off"
              :maxlength="entryMaxLength"
              :aria-invalid="invalid ? 'true' : undefined"
              :aria-describedby="`hint-${current.list}`"
              @blur="touched = value.length > 0"
            />
            <button type="submit" class="antispam__button" :disabled="busy">Добавить</button>
          </div>
          <p
            :id="`hint-${current.list}`"
            class="antispam__hint"
            :class="{ 'antispam__hint--error': invalid }"
          >
            {{ invalid ?? meta.hint }}
          </p>
        </form>

        <h2 class="antispam__subtitle">Записи</h2>
        <p v-if="current.entries.length === 0" class="antispam__muted">Записей нет.</p>
        <ul v-else class="antispam__entries" data-testid="entries">
          <li v-for="e in current.entries" :key="e.id" class="antispam__entry">
            <span class="antispam__value">
              <span>{{ e.value }}</span>
              <span v-if="e.normalized !== e.value" class="antispam__normalized"
                >ищем как «{{ e.normalized }}»</span
              >
              <time class="antispam__time" :datetime="e.addedAt">{{ when(e.addedAt) }}</time>
            </span>
            <span v-if="removing === e.id" class="antispam__confirm">
              <button
                type="button"
                class="antispam__button antispam__button--danger"
                :disabled="busy"
                :aria-label="`Да, удалить «${e.value}»`"
                @click="remove(e.id)"
              >
                Да, удалить
              </button>
              <button type="button" class="antispam__button" :disabled="busy" @click="removing = null">
                Отмена
              </button>
            </span>
            <button
              v-else
              type="button"
              class="antispam__button"
              :aria-label="`Удалить «${e.value}»`"
              @click="removing = e.id"
            >
              Удалить
            </button>
          </li>
        </ul>

        <details v-if="current.builtIn.length > 0" class="antispam__builtin">
          <summary>Встроенные значения ({{ current.builtIn.length }}), только для чтения</summary>
          <ul class="antispam__builtin-list" data-testid="built-in">
            <li v-for="b in current.builtIn" :key="b">{{ b }}</li>
          </ul>
        </details>
      </section>
    </template>
  </div>
</template>

<style scoped>
.antispam {
  max-width: var(--size-measure);
}

.antispam__warning {
  margin: 0 0 var(--space-5);
  padding: var(--space-3);
  border-left: var(--space-1) solid var(--color-warning);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.antispam__muted {
  color: var(--color-muted);
}

.antispam__tabs {
  display: flex;
  gap: var(--space-1);
  margin-bottom: var(--space-4);
  overflow-x: auto;
  border-bottom: var(--size-border) solid var(--color-border);
}

.antispam__tab {
  flex: none;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: 0;
  border-bottom: var(--size-focus-ring) solid transparent;
  background: transparent;
  color: var(--color-muted);
  font: inherit;
  cursor: pointer;
}

.antispam__tab[aria-selected='true'] {
  border-bottom-color: var(--color-accent);
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
}

.antispam__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.antispam__message[role='alert'] {
  color: var(--color-danger);
}

.antispam__policy {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-5);
  margin: 0 0 var(--space-5);
  padding: 0;
  border: 0;
}

.antispam__legend {
  width: 100%;
  margin-bottom: var(--space-2);
  padding: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.antispam__radio {
  display: inline-flex;
  gap: var(--space-2);
  align-items: center;
  min-height: var(--size-touch);
}

.antispam__add {
  margin-bottom: var(--space-5);
}

.antispam__label {
  display: block;
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.antispam__row {
  display: flex;
  gap: var(--space-2);
}

.antispam__input {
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

.antispam__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.antispam__hint {
  margin: var(--space-1) 0 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.antispam__hint--error {
  color: var(--color-danger);
}

.antispam__subtitle {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.antispam__entries,
.antispam__builtin-list {
  margin: 0 0 var(--space-5);
  padding: 0;
  list-style: none;
}

.antispam__entry {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  align-items: center;
  justify-content: space-between;
  padding: var(--space-2) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.antispam__value {
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow-wrap: anywhere;
}

.antispam__normalized,
.antispam__time {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.antispam__confirm {
  display: flex;
  gap: var(--space-2);
}

.antispam__button {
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

.antispam__button--danger {
  border-color: var(--color-danger);
  color: var(--color-danger);
}

.antispam__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

.antispam__builtin summary {
  min-height: var(--size-touch);
  color: var(--color-muted);
  cursor: pointer;
}

.antispam__builtin-list {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-3);
  margin-top: var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
