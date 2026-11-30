<script setup lang="ts">
// «Темы» (#168, ADR-0176): an admin finds a topic (topics.manage) and on its card hides or shows it, renames it with
// a new address (the old one leads to the new), gives it to another owner without their consent (asked once more) and
// merges it into another topic for good (asked twice). Every action goes into the journal on the server.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  changeOwner,
  merge,
  ownerName,
  rename,
  renameProblems,
  setHidden,
  topic as readTopic,
  topicQueryMaxLength,
  topics as readTopics,
  type AdminTopic,
} from '../api/topics'
import { when } from '../people'

const props = defineProps<{ api: ApiClient }>()

const query = ref('')
const list = ref<AdminTopic[] | undefined>()
const next = ref<string | null>(null)
const problem = ref('')
const current = ref<AdminTopic | null>(null)
const message = ref('')
const failed = ref(false)
const busy = ref(false)

const name = ref('')
const address = ref('')
const renameTouched = ref(false)
const renameErrors = computed(() => (renameTouched.value ? renameProblems(name.value, address.value) : {}))

const owner = ref('')
const ownerAsked = ref(false)

const into = ref('')
const target = ref<AdminTopic | null>(null)
const mergeStep = ref<0 | 1 | 2>(0)

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

async function search(more = false) {
  if (!more) {
    list.value = undefined
    next.value = null
  }
  const result = await readTopics(props.api, query.value, more ? next.value : null)
  if (!result.ok) {
    problem.value = result.code === '403' ? 'Темами управляет только администратор.' : 'Темы не загрузились.'
    list.value = []
    return
  }
  problem.value = ''
  list.value = more ? [...(list.value ?? []), ...result.value.items] : result.value.items
  next.value = result.value.nextCursor ?? null
}

function open(t: AdminTopic) {
  current.value = t
  name.value = t.name ?? ''
  address.value = t.nickname ?? ''
  renameTouched.value = false
  owner.value = ''
  ownerAsked.value = false
  into.value = ''
  target.value = null
  mergeStep.value = 0
  say('')
}

function replace(t: AdminTopic) {
  list.value = list.value?.map((x) => (x.id === t.id ? t : x))
  current.value = t
}

async function toggleHidden() {
  const t = current.value
  if (!t) return
  busy.value = true
  const result = await setHidden(props.api, t.id, !t.hidden)
  busy.value = false
  if (!result.ok) return say('Не получилось. Обновите карточку.', true)
  replace(result.value)
  say(result.value.hidden ? 'Тема скрыта.' : 'Тема снова видна.')
}

async function saveName() {
  const t = current.value
  renameTouched.value = true
  if (!t || Object.keys(renameProblems(name.value, address.value)).length > 0) return
  busy.value = true
  const result = await rename(props.api, t.id, name.value, address.value)
  busy.value = false
  if (!result.ok) return say(result.message ?? 'Название не сохранилось.', true)
  replace(result.value)
  renameTouched.value = false
  say('Тема переименована. Старый адрес ведёт на новый.')
}

async function giveAway() {
  const t = current.value
  if (!t || !owner.value.trim()) return
  if (!ownerAsked.value) {
    ownerAsked.value = true
    return
  }
  busy.value = true
  const result = await changeOwner(props.api, t.id, owner.value)
  busy.value = false
  ownerAsked.value = false
  if (!result.ok) return say(result.message ?? 'Владелец не сменился.', true)
  replace(result.value)
  owner.value = ''
  say(`Тема передана: ${ownerName(result.value)}.`)
}

// The other topic is named by its address; the panel finds its id before asking.
async function askMerge() {
  const t = current.value
  const wanted = into.value.trim().replace(/^[/@]/, '').toLowerCase()
  if (!t || !wanted) return
  busy.value = true
  const result = await readTopics(props.api, wanted)
  busy.value = false
  const found = result.ok ? result.value.items.find((x) => x.nickname === wanted && x.id !== t.id) : undefined
  if (!found) return say('Другой темы с таким адресом нет.', true)
  target.value = found
  mergeStep.value = 1
  say('')
}

async function confirmMerge() {
  const t = current.value
  if (!t || !target.value) return
  if (mergeStep.value === 1) {
    mergeStep.value = 2
    return
  }
  busy.value = true
  const result = await merge(props.api, t.id, target.value.id)
  busy.value = false
  mergeStep.value = 0
  if (!result.ok) return say(result.message ?? 'Темы не объединились.', true)
  const gone = await readTopic(props.api, t.id)
  list.value = list.value
    ?.filter((x) => x.id !== t.id)
    .map((x) => (x.id === result.value.id ? result.value : x))
  current.value = gone.ok ? gone.value : null
  say(`«${t.name}» объединена с «${result.value.name}».`)
}

function cancelMerge() {
  mergeStep.value = 0
  target.value = null
}

onMounted(() => search())
</script>

<template>
  <div class="topics">
    <form class="topics__search" role="search" @submit.prevent="search()">
      <label class="topics__label" for="topic-query">Название или адрес</label>
      <div class="topics__row">
        <input
          id="topic-query"
          v-model="query"
          class="topics__input"
          type="search"
          autocomplete="off"
          :maxlength="topicQueryMaxLength"
        />
        <button type="submit" class="topics__button">Найти</button>
      </div>
    </form>

    <p v-if="list === undefined" class="topics__muted">Загружаем…</p>
    <p v-else-if="problem" class="topics__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <p v-if="list.length === 0" class="topics__muted">Тем не найдено.</p>
      <ul v-else class="topics__list" data-testid="topic-list">
        <li v-for="t in list" :key="t.id">
          <button
            type="button"
            class="topics__item"
            :aria-current="current?.id === t.id ? 'true' : undefined"
            @click="open(t)"
          >
            <span class="topics__name">{{ t.name }}</span>
            <span class="topics__meta">/{{ t.nickname }} · подписчиков: {{ t.subscriberCount }}</span>
            <span v-if="t.hidden" class="topics__badge">скрыта</span>
          </button>
        </li>
      </ul>
      <button v-if="next" type="button" class="topics__button" @click="search(true)">Показать ещё</button>
    </template>

    <section v-if="current" class="topics__card" data-testid="topic-card" aria-label="Карточка темы">
      <h2 class="topics__subtitle">{{ current.name }}</h2>
      <p class="topics__meta">
        <span v-if="current.nickname">/{{ current.nickname }} · </span>владелец: {{ ownerName(current) }} ·
        подписчиков: {{ current.subscriberCount }} · создана
        <time :datetime="current.createdAt">{{ when(current.createdAt) }}</time>
      </p>
      <p v-if="message" class="topics__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>

      <p v-if="current.mergedIntoId" class="topics__muted" data-testid="topic-merged">
        Тема объединена с другой ({{ current.mergedIntoId }}): с ней больше ничего не сделать.
      </p>
      <template v-else>
        <div class="topics__block">
          <p class="topics__muted">
            {{
              current.hidden
                ? 'Тема скрыта: её нет в каталоге, поиске и лентах, страница не открывается.'
                : 'Тема видна всем.'
            }}
          </p>
          <button type="button" class="topics__button" :disabled="busy" @click="toggleHidden">
            {{ current.hidden ? 'Показать тему' : 'Скрыть тему' }}
          </button>
        </div>

        <form class="topics__block" novalidate @submit.prevent="saveName">
          <h3 class="topics__heading">Название и адрес</h3>
          <label class="topics__label" for="topic-name">Название</label>
          <input
            id="topic-name"
            v-model="name"
            class="topics__input"
            type="text"
            :aria-invalid="renameErrors.name ? 'true' : undefined"
          />
          <p v-if="renameErrors.name" class="topics__hint topics__hint--error">{{ renameErrors.name }}</p>
          <label class="topics__label" for="topic-address">Адрес</label>
          <input
            id="topic-address"
            v-model="address"
            class="topics__input"
            type="text"
            autocomplete="off"
            :aria-invalid="renameErrors.nickname ? 'true' : undefined"
          />
          <p class="topics__hint" :class="{ 'topics__hint--error': renameErrors.nickname }">
            {{ renameErrors.nickname ?? 'Старый адрес будет вести на новый.' }}
          </p>
          <button type="submit" class="topics__button" :disabled="busy">Сохранить</button>
        </form>

        <form class="topics__block" novalidate @submit.prevent="giveAway">
          <h3 class="topics__heading">Владелец</h3>
          <label class="topics__label" for="topic-owner">Никнейм нового владельца</label>
          <input
            id="topic-owner"
            v-model="owner"
            class="topics__input"
            type="text"
            autocomplete="off"
            @input="ownerAsked = false"
          />
          <p v-if="ownerAsked" class="topics__hint">
            Тема перейдёт к @{{ owner.trim().replace(/^@/, '') }} без его согласия; прежний и новый владелец
            получат уведомление.
          </p>
          <button type="submit" class="topics__button" :disabled="busy || !owner.trim()">
            {{ ownerAsked ? 'Да, передать' : 'Передать тему' }}
          </button>
          <button v-if="ownerAsked" type="button" class="topics__button" @click="ownerAsked = false">
            Отмена
          </button>
        </form>

        <form class="topics__block" novalidate @submit.prevent="askMerge">
          <h3 class="topics__heading">Объединить с другой темой</h3>
          <template v-if="mergeStep === 0">
            <label class="topics__label" for="topic-into">Адрес темы, которая примет эту</label>
            <div class="topics__row">
              <input id="topic-into" v-model="into" class="topics__input" type="text" autocomplete="off" />
              <button type="submit" class="topics__button" :disabled="busy || !into.trim()">
                Объединить…
              </button>
            </div>
          </template>
          <div v-else class="topics__confirm" data-testid="merge-confirm">
            <p v-if="mergeStep === 1">
              Объединить «{{ current.name }}» с «{{ target?.name }}»? Посты и подписчики перейдут туда, адрес
              /{{ current.nickname }} будет вести на /{{ target?.nickname }}, владелец получит уведомление.
            </p>
            <p v-else class="topics__danger">Это нельзя отменить. Точно объединить навсегда?</p>
            <button
              type="button"
              class="topics__button topics__button--danger"
              :disabled="busy"
              @click="confirmMerge"
            >
              {{ mergeStep === 1 ? 'Да, объединить' : 'Объединить навсегда' }}
            </button>
            <button type="button" class="topics__button" @click="cancelMerge">Отмена</button>
          </div>
        </form>
      </template>
    </section>
  </div>
</template>

<style scoped>
.topics {
  max-width: var(--size-measure);
}

.topics__muted,
.topics__meta {
  color: var(--color-muted);
}

.topics__meta {
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.topics__search,
.topics__block {
  margin-bottom: var(--space-5);
}

.topics__label {
  display: block;
  margin: var(--space-2) 0 var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.topics__row {
  display: flex;
  gap: var(--space-2);
}

.topics__input {
  box-sizing: border-box;
  flex: 1;
  width: 100%;
  min-width: 0;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.topics__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.topics__hint {
  margin: var(--space-1) 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.topics__hint--error,
.topics__danger {
  color: var(--color-danger);
}

.topics__list {
  margin: 0 0 var(--space-4);
  padding: 0;
  list-style: none;
}

.topics__item {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: 0;
  border-bottom: var(--size-border) solid var(--color-border);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.topics__item[aria-current='true'] {
  background: var(--color-surface-subtle);
}

.topics__name {
  font-weight: var(--font-weight-medium);
}

.topics__badge {
  align-self: flex-start;
  padding: 0 var(--space-2);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-warning);
  font-size: var(--font-size-sm);
}

.topics__card {
  margin-top: var(--space-5);
  padding-top: var(--space-4);
  border-top: var(--size-border) solid var(--color-border);
}

.topics__subtitle {
  margin: 0 0 var(--space-1);
  font-size: var(--font-size-lg);
}

.topics__heading {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-md);
}

.topics__message {
  margin: var(--space-3) 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.topics__message[role='alert'] {
  color: var(--color-danger);
}

.topics__confirm {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.topics__confirm p {
  width: 100%;
  margin: 0;
}

.topics__button {
  flex: none;
  min-height: var(--size-touch);
  margin-top: var(--space-2);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.topics__row .topics__button {
  margin-top: 0;
}

.topics__button--danger {
  border-color: var(--color-danger);
  color: var(--color-danger);
}

.topics__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
