<script setup lang="ts">
// «Журнал»: the newest lines of the role journal (#160, ADR-0168) and the moderators' journal (#177, ADR-0189) with its
// filters — who acted, what, of which kind, in which days — read page by page. Both are read-only.
import { onMounted, reactive, ref } from 'vue'
import type { ApiClient } from '../api/client'
import { reasonTitle, sanctionReasons, type SanctionReason } from '../api/users'
import { roleAudit, type ModerationJournalLine, type RoleAuditLine } from '../api/admin'
import {
  filterProblem,
  hasNote,
  groundText,
  hasReason,
  journalActions,
  journalKinds,
  journalLineText,
  journalObject,
  journalPage,
  noFilters,
} from '../api/journal'

const props = defineProps<{ api: ApiClient }>()

const roles = ref<RoleAuditLine[] | null>()
const moderation = ref<ModerationJournalLine[] | null>()
const reasons = ref<SanctionReason[]>([])
const more = ref(false)
const busy = ref(false)
const problem = ref<string | null>(null)
const filters = reactive(noFilters())
// The filters of the lines shown: «Ещё» reads further with them, not with what is typed since.
let applied = noFilters()

const time = new Intl.DateTimeFormat('ru-RU', {
  dateStyle: 'short',
  timeStyle: 'short',
  timeZone: 'Europe/Moscow',
})
const at = (value: string) => time.format(new Date(value))
const short = (id: string | null | undefined) => (id ? id.slice(0, 8) : '—')
const roleActions: Record<string, string> = { granted: 'выдана роль', revoked: 'снята роль' }

async function load(next: boolean) {
  const last = moderation.value?.at(-1)
  busy.value = true
  const page = await journalPage(props.api, applied, next && last ? last.id : undefined)
  busy.value = false
  if (!page) {
    if (!next) moderation.value = null
    problem.value = 'Журнал не загрузился.'
    return
  }
  moderation.value = next && moderation.value ? [...moderation.value, ...page.lines] : page.lines
  more.value = page.more
}

async function search() {
  problem.value = filterProblem(filters)
  if (problem.value) return
  applied = { ...filters }
  await load(false)
}

async function reset() {
  Object.assign(filters, noFilters())
  await search()
}

async function byActor(actor: string) {
  Object.assign(filters, noFilters(), { actorId: actor })
  await search()
}

onMounted(async () => {
  const [r, titles] = await Promise.all([
    roleAudit(props.api),
    sanctionReasons(props.api).catch(() => []),
    load(false),
  ])
  roles.value = r
  reasons.value = titles
})
</script>

<template>
  <section class="journal" aria-labelledby="journal-moderation">
    <h2 id="journal-moderation" class="journal__title">Модерация</h2>
    <form
      class="journal__filters"
      novalidate
      aria-label="Фильтры журнала"
      data-testid="journal-filters"
      @submit.prevent="search"
    >
      <label class="journal__field">
        <span class="journal__label">Кто действовал</span>
        <input
          v-model="filters.actorId"
          class="journal__input"
          type="text"
          placeholder="ID аккаунта"
          autocomplete="off"
          spellcheck="false"
        />
      </label>
      <label class="journal__field">
        <span class="journal__label">Действие</span>
        <select v-model="filters.action" class="journal__input" aria-label="Действие">
          <option value="">Любое</option>
          <option v-for="a in journalActions" :key="a.code" :value="a.code">{{ a.title }}</option>
        </select>
      </label>
      <label class="journal__field">
        <span class="journal__label">Вид</span>
        <select v-model="filters.kind" class="journal__input" aria-label="Вид">
          <option value="">Любой</option>
          <option v-for="k in journalKinds" :key="k.code" :value="k.code">{{ k.title }}</option>
        </select>
      </label>
      <label class="journal__field journal__field--date">
        <span class="journal__label">С</span>
        <input v-model="filters.from" class="journal__input" type="date" />
      </label>
      <label class="journal__field journal__field--date">
        <span class="journal__label">По</span>
        <input v-model="filters.to" class="journal__input" type="date" />
      </label>
      <div class="journal__buttons">
        <button type="submit" class="journal__button" :disabled="busy">Показать</button>
        <button type="button" class="journal__button journal__button--quiet" :disabled="busy" @click="reset">
          Сбросить
        </button>
      </div>
    </form>
    <p v-if="problem" class="journal__problem" role="alert">{{ problem }}</p>
    <p v-if="moderation === undefined" class="journal__empty">Загружаем…</p>
    <p v-else-if="moderation === null" class="journal__empty">Записей нет.</p>
    <p v-else-if="moderation.length === 0" class="journal__empty">Записей не найдено.</p>
    <template v-else>
      <ul class="journal__list" data-testid="moderation-journal">
        <li v-for="line in moderation" :key="line.id" class="journal__line">
          <time :datetime="line.at">{{ at(line.at) }}</time>
          <span class="journal__what">{{ journalLineText(line) }}</span>
          <span v-if="journalObject(line)" class="journal__object">{{ journalObject(line) }}</span>
          <span v-if="hasReason(line)" class="journal__reason">
            причина: {{ reasonTitle(reasons, line.reason) }}
          </span>
          <span v-if="groundText(line)" class="journal__ground">основание: {{ groundText(line) }}</span>
          <span v-if="hasNote(line)" class="journal__note">{{ line.note }}</span>
          <button
            type="button"
            class="journal__actor"
            :title="line.actorAccountId"
            :aria-label="`Только действия ${short(line.actorAccountId)}`"
            @click="byActor(line.actorAccountId)"
          >
            {{ short(line.actorAccountId) }}
          </button>
        </li>
      </ul>
      <button
        v-if="more"
        type="button"
        class="journal__button journal__more"
        :disabled="busy"
        @click="load(true)"
      >
        Ещё
      </button>
    </template>
  </section>
  <section class="journal" aria-labelledby="journal-roles">
    <h2 id="journal-roles" class="journal__title">Роли</h2>
    <p v-if="roles === undefined" class="journal__empty">Загружаем…</p>
    <p v-else-if="roles === null" class="journal__empty" role="alert">Журнал не загрузился.</p>
    <p v-else-if="roles.length === 0" class="journal__empty">Записей пока нет.</p>
    <ul v-else class="journal__list" data-testid="role-audit">
      <li v-for="line in roles" :key="line.id" class="journal__line">
        <time :datetime="line.at">{{ at(line.at) }}</time>
        <span>
          {{ roleActions[line.action] ?? line.action }} <b>{{ line.role }}</b> аккаунту
          <code>{{ short(line.accountId) }}</code>
        </span>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.journal + .journal {
  margin-top: var(--space-8);
}

.journal__title {
  margin: 0 0 var(--space-3);
  font-size: var(--font-size-lg);
}

.journal__empty {
  color: var(--color-muted);
}

.journal__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.journal__line {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-4);
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.journal__line time,
.journal__object,
.journal__reason {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.journal__what {
  font-weight: var(--font-weight-medium);
}

.journal__ground,
.journal__note {
  flex-basis: 100%;
}

.journal__actor {
  margin-left: auto;
  padding: 0;
  border: 0;
  background: none;
  color: var(--color-accent);
  font: inherit;
  font-family: var(--font-family-mono);
  font-size: var(--font-size-sm);
  text-decoration: underline;
  cursor: pointer;
}

.journal__filters {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: flex-end;
  margin-bottom: var(--space-4);
}

.journal__field {
  display: flex;
  flex: 1 1 12rem;
  flex-direction: column;
  min-width: 0;
}

.journal__field--date {
  flex: 1 1 9rem;
}

.journal__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.journal__input {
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

.journal__buttons {
  display: flex;
  gap: var(--space-2);
}

.journal__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.journal__button--quiet {
  background: none;
}

.journal__more {
  margin-top: var(--space-4);
}

.journal__problem {
  color: var(--color-danger);
}
</style>
