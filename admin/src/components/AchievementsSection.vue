<script setup lang="ts">
// «Ачивки» (#686, ADR-0260): the rules an admin edits without a release (achievements.manage) — the name, the
// description, the threshold, the place and whether a rule is given — and a new rule over one of the metrics the
// platform counts. A rule is turned off, not deleted: those who earned it keep it.
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  achievementRules,
  addRule,
  inOrder,
  limits,
  metrics,
  metricTitle,
  newRuleProblems,
  ruleProblems,
  updateRule,
  type AchievementRule,
  type NewRuleDraft,
  type RuleDraft,
} from '../api/achievements'

const props = defineProps<{ api: ApiClient }>()

const emptyRule = (): NewRuleDraft => ({
  key: '',
  metric: '',
  title: '',
  description: '',
  threshold: 1,
  position: 100,
  enabled: true,
})

const rules = ref<AchievementRule[] | undefined>()
const drafts = ref<Record<string, RuleDraft>>({})
const errors = ref<Record<string, Record<string, string>>>({})
const added = ref<NewRuleDraft>(emptyRule())
const addErrors = ref<Record<string, string>>({})
const problem = ref('')
const message = ref('')
const failed = ref(false)
const busy = ref(false)

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

function draftOf(rule: AchievementRule): RuleDraft {
  const { title, description, threshold, position, enabled } = rule
  return { title, description, threshold: Number(threshold), position: Number(position), enabled }
}

async function load() {
  const result = await achievementRules(props.api)
  if (!result.ok) {
    problem.value =
      result.code === '403' ? 'Ачивками управляет только администратор.' : 'Ачивки не загрузились.'
    rules.value = []
    return
  }
  problem.value = ''
  rules.value = result.value
  drafts.value = Object.fromEntries(result.value.map((r) => [r.key, draftOf(r)]))
}

async function save(key: string) {
  const draft = drafts.value[key]
  if (!draft || busy.value) return
  const found = ruleProblems(draft)
  errors.value = { ...errors.value, [key]: found }
  if (Object.keys(found).length > 0) return
  busy.value = true
  const result = await updateRule(props.api, key, draft)
  busy.value = false
  if (!result.ok) return say(result.message ?? 'Ачивка не сохранилась.', true)
  rules.value = inOrder((rules.value ?? []).map((r) => (r.key === key ? result.value : r)))
  drafts.value = { ...drafts.value, [key]: draftOf(result.value) }
  say(`Ачивка «${result.value.title}» сохранена.`)
}

async function add() {
  if (busy.value) return
  addErrors.value = newRuleProblems(added.value)
  if (Object.keys(addErrors.value).length > 0) return
  busy.value = true
  const result = await addRule(props.api, added.value)
  busy.value = false
  if (!result.ok) {
    if (result.code === 'achievements.key_taken') {
      addErrors.value = { key: 'Ачивка с таким ключом уже есть.' }
      return
    }
    return say(result.message ?? 'Ачивка не добавилась.', true)
  }
  rules.value = inOrder([...(rules.value ?? []), result.value])
  drafts.value = { ...drafts.value, [result.value.key]: draftOf(result.value) }
  added.value = emptyRule()
  say(`Ачивка «${result.value.title}» добавлена.`)
}

onMounted(load)
</script>

<template>
  <div class="achievements">
    <p class="achievements__muted">
      Новое правило действует со следующего поста, комментария или подписчика человека: тогда ачивку получит и
      тот, кто уже прошёл порог. Полученные ачивки остаются, даже если порог вырос или ачивка выключена.
      Название и описание меняются и у тех, кто её получил.
    </p>
    <p v-if="rules === undefined" class="achievements__muted">Загружаем…</p>
    <p v-else-if="problem" class="achievements__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <p v-if="message" class="achievements__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>
      <ul class="achievements__list" data-testid="achievement-rules">
        <li v-for="r in rules" :key="r.key" class="achievements__entry" :data-key="r.key">
          <form v-if="drafts[r.key]" class="achievements__form" novalidate @submit.prevent="save(r.key)">
            <span class="achievements__key"
              >{{ r.key }} · {{ metricTitle(r.metric) }}<span v-if="!r.enabled"> · выключена</span></span
            >
            <label class="achievements__field">
              <span class="achievements__label">Название</span>
              <input
                v-model="drafts[r.key]!.title"
                class="achievements__input"
                type="text"
                :maxlength="limits.title"
                :aria-invalid="errors[r.key]?.title ? 'true' : undefined"
              />
            </label>
            <label class="achievements__field achievements__field--narrow">
              <span class="achievements__label">Порог</span>
              <input
                v-model.number="drafts[r.key]!.threshold"
                class="achievements__input"
                type="number"
                min="1"
                :max="limits.threshold"
                :aria-invalid="errors[r.key]?.threshold ? 'true' : undefined"
              />
            </label>
            <label class="achievements__field achievements__field--narrow">
              <span class="achievements__label">Место</span>
              <input
                v-model.number="drafts[r.key]!.position"
                class="achievements__input"
                type="number"
                min="1"
                :max="limits.position"
                :aria-invalid="errors[r.key]?.position ? 'true' : undefined"
              />
            </label>
            <label class="achievements__field achievements__field--wide">
              <span class="achievements__label">Описание</span>
              <input
                v-model="drafts[r.key]!.description"
                class="achievements__input"
                type="text"
                :maxlength="limits.description"
                :aria-invalid="errors[r.key]?.description ? 'true' : undefined"
              />
            </label>
            <label class="achievements__check">
              <input v-model="drafts[r.key]!.enabled" type="checkbox" />
              Выдавать
            </label>
            <button
              type="submit"
              class="achievements__button"
              :disabled="busy"
              :aria-label="`Сохранить «${r.key}»`"
            >
              Сохранить
            </button>
            <p v-for="text in Object.values(errors[r.key] ?? {})" :key="text" class="achievements__error">
              {{ text }}
            </p>
          </form>
        </li>
      </ul>
      <h2 class="achievements__subtitle">Новая ачивка</h2>
      <form class="achievements__form" data-testid="achievement-new" novalidate @submit.prevent="add">
        <label class="achievements__field">
          <span class="achievements__label">Ключ, например posts-25 (потом не меняется)</span>
          <input
            v-model="added.key"
            class="achievements__input"
            type="text"
            autocapitalize="none"
            autocomplete="off"
            spellcheck="false"
            :maxlength="limits.key"
            :aria-invalid="addErrors.key ? 'true' : undefined"
          />
        </label>
        <label class="achievements__field">
          <span class="achievements__label">Что считать (потом не меняется)</span>
          <select
            v-model="added.metric"
            class="achievements__input"
            :aria-invalid="addErrors.metric ? 'true' : undefined"
          >
            <option value="" disabled>Выберите</option>
            <option v-for="m in metrics" :key="m.code" :value="m.code">{{ m.title }}</option>
          </select>
        </label>
        <label class="achievements__field achievements__field--wide">
          <span class="achievements__label">Название</span>
          <input
            v-model="added.title"
            class="achievements__input"
            type="text"
            :maxlength="limits.title"
            :aria-invalid="addErrors.title ? 'true' : undefined"
          />
        </label>
        <label class="achievements__field achievements__field--wide">
          <span class="achievements__label">Описание</span>
          <input
            v-model="added.description"
            class="achievements__input"
            type="text"
            :maxlength="limits.description"
            :aria-invalid="addErrors.description ? 'true' : undefined"
          />
        </label>
        <label class="achievements__field achievements__field--narrow">
          <span class="achievements__label">Порог</span>
          <input
            v-model.number="added.threshold"
            class="achievements__input"
            type="number"
            min="1"
            :max="limits.threshold"
            :aria-invalid="addErrors.threshold ? 'true' : undefined"
          />
        </label>
        <label class="achievements__field achievements__field--narrow">
          <span class="achievements__label">Место</span>
          <input
            v-model.number="added.position"
            class="achievements__input"
            type="number"
            min="1"
            :max="limits.position"
            :aria-invalid="addErrors.position ? 'true' : undefined"
          />
        </label>
        <label class="achievements__check">
          <input v-model="added.enabled" type="checkbox" />
          Выдавать
        </label>
        <button type="submit" class="achievements__button" :disabled="busy">Добавить</button>
        <p v-for="text in Object.values(addErrors)" :key="text" class="achievements__error">{{ text }}</p>
      </form>
    </template>
  </div>
</template>

<style scoped>
.achievements {
  max-width: var(--size-measure);
}

.achievements__muted {
  color: var(--color-muted);
}

.achievements__subtitle {
  margin: var(--space-4) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.achievements__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.achievements__message[role='alert'],
.achievements__error {
  color: var(--color-danger);
}

.achievements__list {
  margin: 0 0 var(--space-5);
  padding: 0;
  list-style: none;
}

.achievements__entry {
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.achievements__form {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: flex-end;
}

.achievements__key {
  width: 100%;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.achievements__field {
  display: flex;
  flex: 1 1 12rem;
  flex-direction: column;
  min-width: 0;
}

.achievements__field--narrow {
  flex: 0 0 6rem;
}

.achievements__field--wide {
  flex-basis: 100%;
}

.achievements__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.achievements__input {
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

.achievements__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.achievements__check {
  display: inline-flex;
  gap: var(--space-2);
  align-items: center;
  min-height: var(--size-touch);
}

.achievements__error {
  width: 100%;
  margin: 0;
  font-size: var(--font-size-sm);
}

.achievements__button {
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

.achievements__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
