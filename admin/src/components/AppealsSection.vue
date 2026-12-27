<script setup lang="ts">
// «Обжалования» (#180, ADR-0192): the appeals of moderators' decisions that wait, oldest first. The list leaves out the
// appeals of the moderator's own decisions — an appeal goes to another moderator. Each shows what was decided, the
// reason, the first moderator's words and the author's; the moderator answers the author if they like and upholds the
// decision or overturns it, which lifts the sanction or the ban. The outcome is final and reaches the author as a
// notification; the decision goes to the journal.
import { onMounted, reactive, ref } from 'vue'
import type { ApiClient } from '../api/client'
import { reasonTitle, sanctionReasons, type SanctionReason } from '../api/users'
import { answerMaxLength, decide, kindTitle, pendingAppeals, refusalText, type Appeal } from '../api/appeals'

const props = defineProps<{ api: ApiClient }>()

const appeals = ref<Appeal[] | undefined>()
const reasons = ref<SanctionReason[]>([])
const problem = ref('')
const answers = reactive<Record<string, string>>({})
const message = ref('')
const failed = ref(false)
const busy = ref<string>()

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
  const result = await pendingAppeals(props.api)
  if (!result.ok) {
    problem.value = refusalText(result.code, 'Список не загрузился.')
    appeals.value = []
    return
  }
  problem.value = ''
  appeals.value = result.value
}

async function rule(appeal: Appeal, outcome: 'upheld' | 'overturned') {
  busy.value = appeal.id
  const result = await decide(props.api, appeal.id, outcome, answers[appeal.id] ?? '')
  busy.value = undefined
  if (!result.ok) {
    say(refusalText(result.code, result.message), true)
    if (result.code === 'moderation.appeal_already_decided') await load()
    return
  }
  appeals.value = (appeals.value ?? []).filter((a) => a.id !== appeal.id)
  say(
    outcome === 'overturned'
      ? 'Решение отменено и снято. Автор получит уведомление.'
      : 'Решение оставлено в силе. Автор получит уведомление.',
  )
}

onMounted(async () => {
  const [titles] = await Promise.all([sanctionReasons(props.api).catch(() => []), load()])
  reasons.value = titles
})
</script>

<template>
  <div class="appeals">
    <p class="appeals__muted">
      Автор обжалует решение один раз. Ваш ответ окончательный и придёт автору уведомлением. Обжалования ваших
      собственных решений сюда не попадают.
    </p>
    <p v-if="message" class="appeals__message" :role="failed ? 'alert' : 'status'">{{ message }}</p>
    <p v-if="appeals === undefined" class="appeals__muted">Загружаем…</p>
    <p v-else-if="problem" class="appeals__muted" role="alert">{{ problem }}</p>
    <p v-else-if="appeals.length === 0" class="appeals__muted">Обжалований нет.</p>
    <ul v-else class="appeals__list" data-testid="appeals">
      <li v-for="a in appeals" :key="a.id" class="appeals__entry" :data-appeal="a.id">
        <p class="appeals__head">
          <strong>{{ kindTitle(a.kind) }}</strong>
          <span v-if="a.postId" class="appeals__muted">пост {{ a.postId }}</span>
          <span v-else class="appeals__muted">аккаунт {{ a.authorAccountId }}</span>
          <time class="appeals__muted" :datetime="a.filedAt">{{ at(a.filedAt) }}</time>
        </p>
        <p class="appeals__text">
          Причина: {{ reasonTitle(reasons, a.reason)
          }}<template v-if="a.note">. Модератор: {{ a.note }}</template>
        </p>
        <p v-if="a.commentText" class="appeals__text">Комментарий: {{ a.commentText }}</p>
        <blockquote class="appeals__quote">{{ a.text }}</blockquote>
        <label class="appeals__field">
          <span class="appeals__label">Ответ автору</span>
          <textarea
            v-model="answers[a.id]"
            class="appeals__input"
            rows="2"
            :maxlength="answerMaxLength"
          ></textarea>
        </label>
        <div class="appeals__actions">
          <button
            type="button"
            class="appeals__button"
            :disabled="busy === a.id"
            @click="rule(a, 'overturned')"
          >
            Отменить решение
          </button>
          <button type="button" class="appeals__button" :disabled="busy === a.id" @click="rule(a, 'upheld')">
            Оставить в силе
          </button>
        </div>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.appeals {
  max-width: var(--size-measure);
}

.appeals__muted {
  color: var(--color-muted);
}

.appeals__message {
  margin: var(--space-4) 0 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.appeals__message[role='alert'] {
  color: var(--color-danger);
}

.appeals__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.appeals__entry {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-4) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.appeals__head,
.appeals__text {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  margin: 0;
}

.appeals__quote {
  margin: 0;
  padding: var(--space-2) var(--space-3);
  border-left: var(--size-border) solid var(--color-border-strong);
}

.appeals__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.appeals__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.appeals__input {
  box-sizing: border-box;
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  resize: vertical;
}

.appeals__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.appeals__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.appeals__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
