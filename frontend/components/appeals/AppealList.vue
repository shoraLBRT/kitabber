<script setup lang="ts">
// The author's page of appeals (E15-21, FR-MOD, ADR-0192, docs/content-policy.md «Прозрачность»): the sanctions of
// their posts and their bans that hold, the newest first, each with its reason and the point of the rules. One not yet
// appealed has a form: the author says why the decision is wrong and appeals it once; one appealed says it waits for
// another moderator or, decided, that the decision stays and the moderator's answer. An overturned decision is lifted
// and leaves the list; the outcome comes as a notification. Until the list is read the page shows a skeleton,
// «Повторить» when it could not be, and a hint for an empty list. The calls come in as `api` (api/appeals.ts), so the
// page is tested without a server.
import { onMounted, reactive, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import UiState from '../ui/UiState.vue'
import { appealMaxLength, appealProblem, type Appealable, type AppealsApi } from '../../api/appeals'
import { termText } from '../../api/restrictions'
import { locale, t } from '../../i18n'

const props = defineProps<{ api: AppealsApi }>()

const state = ref<'loading' | 'error' | 'ready'>('loading')
const items = ref<Appealable[]>([])
const texts = reactive<Record<string, string>>({})
const errors = reactive<Record<string, string | undefined>>({})
const sending = ref<string>()

const dateFormat = new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'long', year: 'numeric' })

const postKinds = [
  'feed_exclusion',
  'topic_removal',
  'unpublishing',
  'deletion',
  'comment_deletion',
  'comment_thread_hiding',
] as const
const banKinds = ['general', 'messages'] as const

async function load() {
  state.value = 'loading'
  const result = await props.api.load()
  if (result.status !== 200 || !Array.isArray(result.body)) {
    state.value = 'error'
    return
  }
  items.value = result.body as Appealable[]
  state.value = 'ready'
}

onMounted(load)

function title(item: Appealable): string {
  if (item.subject === 'ban') {
    const kind = banKinds.find((k) => k === item.kind) ?? 'general'
    return t(`appeals.ban.${kind}`, { term: termText(item.until) })
  }
  const kind = postKinds.find((k) => k === item.kind)
  return kind ? t(`appeals.sanction.${kind}`) : t('appeals.sanction.unknown')
}

function reason(item: Appealable): string {
  const text = item.rule
    ? t('notifications.reasonWithRule', { reason: item.reasonTitle, rule: item.rule })
    : t('notifications.reason', { reason: item.reasonTitle })
  return item.note ? `${text} ${item.note}` : text
}

async function file(item: Appealable) {
  const text = texts[item.subjectId] ?? ''
  const problem = appealProblem(text)
  if (problem) {
    errors[item.subjectId] = t(`appeals.${problem}`, { max: appealMaxLength })
    return
  }
  errors[item.subjectId] = undefined
  sending.value = item.subjectId
  const result = await props.api.file({ subject: item.subject, subjectId: item.subjectId, text: text.trim() })
  sending.value = undefined
  if (result.status === 201) {
    item.appeal = result.body as Appealable['appeal']
    return
  }
  if (result.status === 409) {
    await load()
    return
  }
  errors[item.subjectId] = result.status === 401 ? t('settings.sessionEnded') : t('appeals.fileFailed')
}
</script>

<template>
  <section class="appeals" data-testid="appeals" :aria-busy="state === 'loading'">
    <h1 class="appeals__title">{{ t('appeals.title') }}</h1>
    <p class="appeals__hint">{{ t('appeals.hint') }}</p>

    <template v-if="state === 'loading'">
      <span class="visually-hidden" role="status">{{ t('appeals.loading') }}</span>
      <div class="appeals__skeleton" data-testid="appeals-loading" />
    </template>

    <UiState v-else-if="state === 'error'" tone="error">
      {{ t('appeals.loadFailed') }}
      <template #actions>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="items.length === 0">{{ t('appeals.empty') }}</UiState>

    <ul v-else class="appeals__list">
      <li v-for="item in items" :key="item.subjectId" class="appeals__item" data-testid="appealable">
        <p class="appeals__name">
          <NuxtLink v-if="item.postId && item.kind !== 'deletion'" :to="`/u/-/${item.postId}`">{{
            title(item)
          }}</NuxtLink>
          <template v-else>{{ title(item) }}</template>
        </p>
        <p v-if="item.commentText" class="appeals__reason" data-testid="appeal-comment">
          {{ t('appeals.comment', { text: item.commentText }) }}
        </p>
        <p class="appeals__reason">{{ reason(item) }}</p>
        <p class="appeals__time">
          {{ t('appeals.since', { date: dateFormat.format(new Date(item.appliedAt)) }) }}
        </p>

        <div v-if="!item.appeal" class="appeals__form">
          <UiField
            v-model="texts[item.subjectId]"
            :label="t('appeals.textLabel')"
            :hint="t('appeals.once')"
            :error="errors[item.subjectId]"
            multiline
            :rows="3"
            :maxlength="appealMaxLength"
            data-testid="appeal-text"
          />
          <div>
            <UiButton :loading="sending === item.subjectId" data-testid="appeal-file" @click="file(item)">
              {{ t('appeals.file') }}
            </UiButton>
          </div>
        </div>
        <p
          v-else-if="!item.appeal.outcome"
          class="appeals__status"
          role="status"
          data-testid="appeal-pending"
        >
          {{ t('appeals.pending') }}
        </p>
        <p v-else class="appeals__status" data-testid="appeal-upheld">
          {{ t('appeals.upheld') }}
          <template v-if="item.appeal.answer"
            >{{ ' ' }}{{ t('appeals.answer', { answer: item.appeal.answer }) }}</template
          >
        </p>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.appeals {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.appeals__title {
  margin: 0;
  font-size: var(--font-size-xl);
}

.appeals__list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.appeals__item {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-4) 0;
  border-bottom: var(--size-border) solid var(--color-border);
}

.appeals__name,
.appeals__reason,
.appeals__time,
.appeals__hint,
.appeals__status {
  margin: 0;
  overflow-wrap: anywhere;
}

.appeals__name {
  font-weight: var(--font-weight-medium);
}

.appeals__time,
.appeals__hint {
  color: var(--color-muted);
}

.appeals__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.appeals__skeleton {
  height: calc(var(--size-touch) * 3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>
