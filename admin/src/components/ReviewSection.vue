<script setup lang="ts">
// «Проверка» (#537, ADR-0175): the antispam's review queue (review.queue, ADR-0172), oldest first by pages, and the
// chosen item with its text. The text is the held content's excerpt as plain text: the panel never renders it as HTML.
// «Одобрить» publishes it, «Отклонить» removes it (a post is deleted for spam); both ask once more and take the item
// out of the queue. On a phone the item takes the list's place.
import { computed, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  decide,
  guestAccount,
  reasonTitle,
  reviewQueue,
  type Decision,
  type ReviewItem,
} from '../api/antispam'
import { userCardHash } from '../access'
import { when } from '../people'

const props = defineProps<{ api: ApiClient; permissions: string[] }>()

const items = ref<ReviewItem[] | undefined>()
const next = ref<string | null>(null)
const problem = ref('')
const message = ref('')
const busy = ref(false)
const selected = ref<string | null>(null)
const asking = ref<Decision | null>(null)

const item = computed(() => items.value?.find((i) => i.id === selected.value))
const canSeeUsers = computed(() => props.permissions.includes('accounts.view'))
const kinds: Record<string, string> = { post: 'Пост', comment: 'Комментарий' }
const kindOf = (i: ReviewItem) => kinds[i.contentKind] ?? i.contentKind
const short = (text: string) => (text.length > 140 ? `${text.slice(0, 140).trimEnd()}…` : text)

async function load(more = false) {
  busy.value = true
  const page = await reviewQueue(props.api, more ? next.value : null)
  busy.value = false
  if (!page.ok) {
    problem.value = page.code === '403' ? 'Нет права проверять очередь.' : 'Очередь не загрузилась.'
    if (!more) items.value = []
    return
  }
  problem.value = ''
  items.value = more ? [...(items.value ?? []), ...page.value.items] : page.value.items
  next.value = page.value.nextCursor ?? null
}

function open(id: string) {
  selected.value = id
  asking.value = null
  message.value = ''
}

async function confirm(decision: Decision) {
  const current = item.value
  if (!current) return
  busy.value = true
  const result = await decide(props.api, current.id, decision)
  busy.value = false
  asking.value = null
  if (
    !result.ok &&
    result.code !== 'moderation.review_decided' &&
    result.code !== 'moderation.review_not_found'
  ) {
    message.value = 'Решение не сохранилось. Попробуйте ещё раз.'
    return
  }
  // Decided here or by another moderator meanwhile: either way it has left the queue.
  items.value = items.value?.filter((i) => i.id !== current.id)
  selected.value = null
  message.value = result.ok
    ? decision === 'approve'
      ? `${kindOf(current)} одобрен и опубликован.`
      : `${kindOf(current)} отклонён.`
    : 'Этот элемент уже проверил другой модератор.'
}

onMounted(() => load())
</script>

<template>
  <div class="review" :class="{ 'review--open': item }">
    <div class="review__list">
      <p v-if="message" class="review__message" role="status">{{ message }}</p>
      <p v-if="problem" class="review__muted" role="alert">{{ problem }}</p>
      <p v-if="items === undefined" class="review__muted">Загружаем…</p>
      <p v-else-if="items.length === 0 && !problem" class="review__muted">Очередь пуста.</p>
      <ul v-else-if="items.length > 0" class="review__items" data-testid="review-list">
        <li v-for="i in items" :key="i.id">
          <button
            type="button"
            class="review__item"
            :aria-current="i.id === selected ? 'true' : undefined"
            @click="open(i.id)"
          >
            <span class="review__head">
              <span class="review__kind">{{ kindOf(i) }}</span>
              <time :datetime="i.createdAt">{{ when(i.createdAt) }}</time>
            </span>
            <span class="review__excerpt">{{ short(i.excerpt) }}</span>
            <span class="review__reasons">{{ i.reasons.map(reasonTitle).join(' · ') }}</span>
          </button>
        </li>
      </ul>
      <button v-if="next" type="button" class="review__button" :disabled="busy" @click="load(true)">
        Показать ещё
      </button>
    </div>

    <article v-if="item" class="review__card" data-testid="review-item" aria-labelledby="review-title">
      <header class="review__card-head">
        <button type="button" class="review__back" @click="selected = null">← К очереди</button>
        <h2 id="review-title" class="review__title">{{ kindOf(item) }} на проверке</h2>
      </header>
      <dl class="review__facts">
        <dt>Автор</dt>
        <dd>
          <span v-if="item.authorAccountId === guestAccount">Гость</span>
          <a v-else-if="canSeeUsers" :href="userCardHash(item.authorAccountId)">Карточка автора</a>
          <code v-else>{{ item.authorAccountId }}</code>
        </dd>
        <dt>Поставлен</dt>
        <dd>
          <time :datetime="item.createdAt">{{ when(item.createdAt) }}</time>
        </dd>
        <dt>Причины</dt>
        <dd>
          <ul class="review__reason-list">
            <li v-for="r in item.reasons" :key="r">{{ reasonTitle(r) }}</li>
          </ul>
        </dd>
        <dt>Пост</dt>
        <dd>
          <code>{{ item.postId }}</code>
        </dd>
      </dl>
      <h3 class="review__subtitle">Текст</h3>
      <!-- Text interpolation only: the excerpt is escaped, never parsed as HTML. -->
      <p class="review__text" data-testid="review-text">{{ item.excerpt }}</p>

      <div v-if="asking" class="review__confirm" role="group" aria-label="Подтверждение">
        <p class="review__question">
          {{
            asking === 'approve'
              ? `Одобрить: ${kindOf(item).toLowerCase()} будет опубликован?`
              : item.contentKind === 'post'
                ? 'Отклонить: пост будет удалён как спам, автор получит уведомление?'
                : 'Отклонить: комментарий останется скрытым?'
          }}
        </p>
        <div class="review__actions">
          <button
            type="button"
            class="review__button"
            :class="asking === 'reject' ? 'review__button--danger' : 'review__button--primary'"
            :disabled="busy"
            @click="confirm(asking)"
          >
            {{ asking === 'approve' ? 'Да, одобрить' : 'Да, отклонить' }}
          </button>
          <button type="button" class="review__button" :disabled="busy" @click="asking = null">Отмена</button>
        </div>
      </div>
      <div v-else class="review__actions">
        <button type="button" class="review__button review__button--primary" @click="asking = 'approve'">
          Одобрить
        </button>
        <button type="button" class="review__button review__button--danger" @click="asking = 'reject'">
          Отклонить
        </button>
      </div>
    </article>
  </div>
</template>

<style scoped>
.review {
  display: grid;
  grid-template-columns: minmax(0, var(--size-aside)) minmax(0, 1fr);
  gap: var(--space-6);
  align-items: start;
}

.review__muted {
  color: var(--color-muted);
}

.review__message {
  margin: 0 0 var(--space-4);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.review__items {
  margin: 0 0 var(--space-4);
  padding: 0;
  list-style: none;
}

.review__item {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-3);
  border: 0;
  border-bottom: var(--size-border) solid var(--color-border);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.review__item:hover,
.review__item[aria-current='true'] {
  background: var(--color-surface-subtle);
}

.review__head {
  display: flex;
  gap: var(--space-3);
  justify-content: space-between;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.review__kind {
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
}

.review__excerpt {
  overflow-wrap: anywhere;
}

.review__reasons {
  color: var(--color-danger);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.review__card-head {
  margin-bottom: var(--space-4);
}

.review__back {
  display: none;
  min-height: var(--size-touch);
  margin-bottom: var(--space-2);
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-accent);
  font: inherit;
  cursor: pointer;
}

.review__title {
  margin: 0;
  font-size: var(--font-size-xl);
  line-height: var(--line-height-tight);
}

.review__facts {
  display: grid;
  grid-template-columns: max-content minmax(0, 1fr);
  gap: var(--space-2) var(--space-4);
  margin: 0 0 var(--space-5);
}

.review__facts dt {
  color: var(--color-muted);
}

.review__facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}

.review__reason-list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.review__subtitle {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-md);
}

.review__text {
  margin: 0 0 var(--space-5);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.review__question {
  margin: 0 0 var(--space-3);
}

.review__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.review__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.review__button--primary {
  border-color: var(--color-accent);
  background: var(--color-accent);
  color: var(--color-on-accent);
}

.review__button--danger {
  border-color: var(--color-danger);
  color: var(--color-danger);
}

.review__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

@media (width < 1024px) {
  .review {
    grid-template-columns: minmax(0, 1fr);
  }

  .review--open .review__list {
    display: none;
  }

  .review__back {
    display: block;
  }
}
</style>
