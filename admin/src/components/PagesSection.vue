<script setup lang="ts">
// «Страницы» (#169, ADR-0178): the static pages of the site — «О проекте», «Правила», the privacy policy and the rules
// of recommendations — under settings.manage (an admin's). An admin picks a page, edits its title and text and saves a
// new revision, which the site shows at once; the history lists the earlier revisions, and one of them can be taken
// back into the form and saved again. The texts themselves are the owner's (#158): while none is saved, the site
// shows a placeholder.
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  bodyMaxLength,
  pageProblems,
  revisions as loadRevisions,
  savePage,
  sitePath,
  staticPage,
  staticPages,
  titleMaxLength,
  type StaticPage,
  type StaticPageRevision,
  type StaticPageSummary,
} from '../api/pages'
import { when } from '../people'

const props = defineProps<{ api: ApiClient }>()

const pages = ref<StaticPageSummary[] | undefined>()
const problem = ref('')
const selected = ref<string | null>(null)
const current = ref<StaticPage | null>(null)
const history = ref<StaticPageRevision[]>([])
const title = ref('')
const body = ref('')
const errors = ref<Record<string, string>>({})
const message = ref('')
const failed = ref(false)
const busy = ref(false)

function say(text: string, error = false) {
  message.value = text
  failed.value = error
}

async function loadList() {
  const result = await staticPages(props.api)
  if (!result.ok) {
    problem.value =
      result.code === '403' || result.code === 'forbidden'
        ? 'Страницы ведёт только администратор.'
        : 'Список страниц не загрузился.'
    pages.value = []
    return
  }
  problem.value = ''
  pages.value = result.value
}

async function open(slug: string) {
  selected.value = slug
  current.value = null
  history.value = []
  errors.value = {}
  say('')
  const [page, past] = await Promise.all([staticPage(props.api, slug), loadRevisions(props.api, slug)])
  if (!page.ok || !past.ok) {
    say('Страница не загрузилась.', true)
    return
  }
  current.value = page.value
  history.value = past.value
  title.value = page.value.title
  body.value = page.value.placeholder ? '' : page.value.body
}

function take(revision: StaticPageRevision) {
  title.value = revision.title
  body.value = revision.body
  say(`В форму взята правка №${revision.number}. Сохраните, чтобы сайт её показал.`)
}

async function save() {
  const page = current.value
  if (!page || !selected.value) return
  errors.value = pageProblems(title.value, body.value)
  if (Object.keys(errors.value).length > 0) return
  busy.value = true
  const result = await savePage(props.api, selected.value, {
    title: title.value,
    body: body.value,
    revision: page.revision,
  })
  busy.value = false
  if (!result.ok) {
    say(
      result.code === 'pages.revision_conflict'
        ? 'Страницу уже изменил кто-то другой. Откройте её заново и повторите правку.'
        : (result.message ?? 'Страница не сохранилась.'),
      true,
    )
    return
  }
  const slug = selected.value
  await Promise.all([open(slug), loadList()])
  say(`Сохранено: правка №${result.value.revision}. Сайт уже показывает новый текст.`)
}

onMounted(loadList)
</script>

<template>
  <div class="pages">
    <p class="pages__muted">
      Тексты статических страниц сайта. Каждое сохранение — новая правка: сайт сразу показывает её, прежние
      остаются в истории.
    </p>
    <p v-if="pages === undefined" class="pages__muted">Загружаем…</p>
    <p v-else-if="problem" class="pages__muted" role="alert">{{ problem }}</p>
    <template v-else>
      <ul class="pages__list" data-testid="static-pages">
        <li v-for="p in pages" :key="p.slug">
          <button
            type="button"
            class="pages__pick"
            :aria-pressed="selected === p.slug"
            :data-slug="p.slug"
            @click="open(p.slug)"
          >
            <span class="pages__pick-title">{{ p.title }}</span>
            <span class="pages__muted">
              {{ sitePath(p.slug) }} ·
              {{ p.revision === 0 ? 'текст не сохранён' : `правка №${p.revision}, ${when(p.updatedAt!)}` }}
            </span>
          </button>
        </li>
      </ul>
      <p v-if="message" class="pages__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>
      <form v-if="current" class="pages__form" novalidate data-testid="page-form" @submit.prevent="save">
        <p v-if="current.placeholder" class="pages__muted">
          Текст ещё не сохранён — сайт показывает заглушку: «{{ current.body }}»
        </p>
        <label class="pages__field">
          <span class="pages__label">Заголовок</span>
          <input
            v-model="title"
            class="pages__input"
            type="text"
            :maxlength="titleMaxLength"
            :aria-invalid="errors.title ? 'true' : undefined"
          />
        </label>
        <p v-if="errors.title" class="pages__error">{{ errors.title }}</p>
        <label class="pages__field">
          <span class="pages__label">Текст</span>
          <textarea
            v-model="body"
            class="pages__input pages__text"
            rows="16"
            :maxlength="bodyMaxLength"
            :aria-invalid="errors.body ? 'true' : undefined"
          />
        </label>
        <p class="pages__muted">
          Абзацы разделяйте пустой строкой. Строка «## » в начале абзаца — подзаголовок, строки «- » — список.
        </p>
        <p v-if="errors.body" class="pages__error">{{ errors.body }}</p>
        <button type="submit" class="pages__button" :disabled="busy">Сохранить</button>
      </form>
      <section v-if="current" class="pages__history" aria-labelledby="pages-history">
        <h2 id="pages-history" class="pages__subtitle">История правок</h2>
        <p v-if="history.length === 0" class="pages__muted">Правок пока нет.</p>
        <ol v-else class="pages__revisions" data-testid="page-history">
          <li v-for="r in history" :key="r.number" class="pages__revision">
            <span>№{{ r.number }} · {{ when(r.editedAt) }} · «{{ r.title }}»</span>
            <button type="button" class="pages__button" @click="take(r)">Взять этот текст</button>
          </li>
        </ol>
      </section>
    </template>
  </div>
</template>

<style scoped>
.pages__muted {
  margin: 0 0 var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.pages__subtitle {
  margin: var(--space-4) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.pages__list,
.pages__revisions {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0 0 var(--space-4);
  padding: 0;
  list-style: none;
}

.pages__pick {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.pages__pick[aria-pressed='true'] {
  border-color: var(--color-accent);
}

.pages__pick .pages__muted {
  margin: 0;
}

.pages__pick-title {
  font-weight: var(--font-weight-medium);
}

.pages__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.pages__message[role='alert'],
.pages__error {
  color: var(--color-danger);
}

.pages__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.pages__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.pages__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.pages__input {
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

.pages__text {
  padding: var(--space-2) var(--space-3);
  resize: vertical;
}

.pages__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.pages__error {
  margin: 0;
  font-size: var(--font-size-sm);
}

.pages__revision {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: center;
  justify-content: space-between;
  padding: var(--space-2) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.pages__button {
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

.pages__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
