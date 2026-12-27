<script setup lang="ts">
// «Проверка» (#537, ADR-0175; the moderator's workplace, #162, ADR-0177): the review queue (review.queue, ADR-0172),
// oldest first by pages, the pace of the queue, and the chosen item with its whole text and its author's context. The
// text is plain text: the panel never renders it as HTML. «Одобрить» publishes it, «Скрыть» takes a post off to its
// author's drafts and keeps a comment hidden, «Удалить» deletes it; each asks once more and takes the item out of the
// queue, and the next item opens. Everything works from the keyboard: J/K or the arrows move, A/H/D ask, Enter
// confirms, Esc cancels. On a phone the item takes the list's place. Flagged content (#540, ADR-0181) is visible
// meanwhile: «Одобрить» just closes the item, and a flagged comment is deleted or approved, never hidden.
// An image the classifier held (E15-19, ADR-0187) shows the API's re-encoded copy; it is approved or deleted, never
// hidden. A mailing in private messages (E13-09, ADR-0218) is refused already: the item has its text, its sender and how
// many people got it, nothing of the dialogs, and the moderator only says whether it was spam.
// «Скрытые» (#620, ADR-0274) lists what the queue hid, newest first: a comment is returned from there («Вернуть», asked
// once more), a hidden post from its sanctions.
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import {
  decide,
  decisionOfKey,
  duration,
  guestAccount,
  reasonTitle,
  reviewCard,
  reviewQueue,
  reviewStats,
  restore,
  type Decision,
  type ReviewCard,
  type ReviewItem,
  type ReviewStats,
} from '../api/antispam'
import { banKinds } from '../api/users'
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
const card = ref<ReviewCard | null>(null)
const stats = ref<ReviewStats | null>(null)
const confirmButton = ref<HTMLButtonElement | null>(null)
const view = ref<'queue' | 'hidden'>('queue')
const restoring = ref(false)

const item = computed(() => items.value?.find((i) => i.id === selected.value))
const text = computed(() => (card.value?.item.id === selected.value ? card.value.text : item.value?.excerpt))
const image = computed(() => (card.value?.item.id === selected.value ? card.value.image : null))
const author = computed(() => (card.value?.item.id === selected.value ? card.value.author : null))
const pace = computed(() => {
  const s = stats.value
  if (!s) return ''
  return [
    `В очереди: ${s.pending}`,
    s.oldestPendingAt ? `самый старый с ${when(s.oldestPendingAt)}` : null,
    `решено за ${s.days} дн.: ${s.decided}`,
    s.averageDecisionSeconds != null ? `среднее время решения: ${duration(s.averageDecisionSeconds)}` : null,
  ]
    .filter(Boolean)
    .join(' · ')
})
const canSeeUsers = computed(() => props.permissions.includes('accounts.view'))
const kinds: Record<string, string> = {
  post: 'Пост',
  comment: 'Комментарий',
  image: 'Изображение',
  message: 'Рассылка в сообщениях',
}
const kindOf = (i: ReviewItem) => kinds[i.contentKind] ?? i.contentKind
const short = (value: string) => (value.length > 140 ? `${value.slice(0, 140).trimEnd()}…` : value)
const banTitle = (kind: string) => banKinds.find((k) => k.kind === kind)?.title ?? kind

const decisions: { decision: Decision; title: string; key: string }[] = [
  { decision: 'approve', title: 'Одобрить', key: 'A' },
  { decision: 'hide', title: 'Скрыть', key: 'H' },
  { decision: 'reject', title: 'Удалить', key: 'D' },
]
const mailingTitles: Record<Decision, string> = { approve: 'Не спам', hide: 'Скрыть', reject: 'Это спам' }
const isMailing = (i: ReviewItem) => i.contentKind === 'message'
const decisionTitle = (i: ReviewItem, d: Decision) =>
  isMailing(i) ? mailingTitles[d] : decisions.find((x) => x.decision === d)!.title
const flagged = (i: ReviewItem) => i.held === false && !isMailing(i)
const available = (i: ReviewItem) =>
  decisions.filter(
    (d) =>
      !(
        d.decision === 'hide' &&
        ((flagged(i) && i.contentKind === 'comment') || i.contentKind === 'image' || isMailing(i))
      ),
  )

function question(current: ReviewItem, decision: Decision): string {
  // An image the classifier held (E15-19, ADR-0187) is hidden already: it is shown again or removed.
  if (current.contentKind === 'image') {
    return decision === 'approve'
      ? 'Одобрить: изображение снова увидят читатели?'
      : 'Удалить: изображение будет удалено как откровенный контент?'
  }
  if (isMailing(current)) {
    return decision === 'approve'
      ? 'Не спам: рассылка уйдёт из очереди без последствий для отправителя?'
      : 'Это спам: решение попадёт в журнал, отправленные сообщения останутся. Запретить писать можно в карточке автора.'
  }
  const post = current.contentKind === 'post'
  if (decision === 'approve') {
    return flagged(current)
      ? `Одобрить: ${kindOf(current).toLowerCase()} останется опубликованным?`
      : `Одобрить: ${kindOf(current).toLowerCase()} будет опубликован?`
  }
  if (decision === 'hide') {
    return post
      ? 'Скрыть: пост станет черновиком автора и не опубликуется до снятия санкции, автор получит уведомление?'
      : 'Скрыть: комментарий останется скрытым?'
  }
  return post
    ? 'Удалить: пост будет удалён как спам, автор получит уведомление?'
    : 'Удалить: комментарий будет удалён?'
}

const done: Record<Decision, string> = { approve: 'одобрен и опубликован', hide: 'скрыт', reject: 'удалён' }
// The image is neuter in Russian, and approving it shows it again rather than publishes it.
const doneImage: Record<Decision, string> = { approve: 'одобрено', hide: 'скрыто', reject: 'удалено' }

async function load(more = false) {
  busy.value = true
  const page = await reviewQueue(
    props.api,
    more ? next.value : null,
    view.value === 'hidden' ? 'hidden' : undefined,
  )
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

async function loadStats() {
  const result = await reviewStats(props.api)
  stats.value = result.ok ? result.value : null
}

async function show(which: 'queue' | 'hidden') {
  if (view.value === which) return
  view.value = which
  close()
  items.value = undefined
  next.value = null
  message.value = ''
  await load()
}

async function open(id: string) {
  selected.value = id
  asking.value = null
  restoring.value = false
  card.value = null
  const result = await reviewCard(props.api, id)
  // Without the card the excerpt stands for the text, and the author is a link or an id as in the list.
  if (result.ok && selected.value === id) card.value = result.value
}

function close() {
  selected.value = null
  asking.value = null
  restoring.value = false
}

async function askRestore() {
  restoring.value = true
  await nextTick()
  confirmButton.value?.focus()
}

async function confirmRestore() {
  const current = item.value
  if (!current || busy.value) return
  busy.value = true
  const result = await restore(props.api, current.id)
  busy.value = false
  restoring.value = false
  if (
    !result.ok &&
    result.code !== 'moderation.review_decided' &&
    result.code !== 'moderation.review_not_found'
  ) {
    message.value = 'Комментарий не вернулся. Попробуйте ещё раз.'
    return
  }
  // Returned here or by another moderator meanwhile: either way it is no longer hidden.
  items.value = items.value?.filter((i) => i.id !== current.id)
  selected.value = null
  message.value = result.ok ? 'Комментарий возвращён.' : 'Этот комментарий уже вернул другой модератор.'
  void loadStats()
}

async function ask(decision: Decision) {
  asking.value = decision
  await nextTick()
  confirmButton.value?.focus()
}

function move(step: number) {
  const list = items.value ?? []
  if (list.length === 0) return
  const at = list.findIndex((i) => i.id === selected.value)
  const to = at < 0 ? (step > 0 ? 0 : list.length - 1) : Math.min(list.length - 1, Math.max(0, at + step))
  if (list[to] && list[to].id !== selected.value) void open(list[to].id)
}

async function confirm(decision: Decision) {
  const current = item.value
  if (!current || busy.value) return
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
  // Decided here or by another moderator meanwhile: either way it has left the queue, and the next one opens.
  const at = items.value?.findIndex((i) => i.id === current.id) ?? -1
  items.value = items.value?.filter((i) => i.id !== current.id)
  const following = items.value?.[Math.min(at, (items.value?.length ?? 0) - 1)]
  selected.value = null
  message.value = result.ok
    ? isMailing(current)
      ? `Рассылка: ${mailingTitles[decision].toLowerCase()}.`
      : current.contentKind === 'image'
        ? `${kindOf(current)} ${doneImage[decision]}.`
        : `${kindOf(current)} ${decision === 'approve' && flagged(current) ? 'одобрен' : done[decision]}.`
    : 'Этот элемент уже проверил другой модератор.'
  void loadStats()
  if (following) await open(following.id)
}

function typing(target: EventTarget | null): boolean {
  const element = target as HTMLElement | null
  return !!element && (/^(INPUT|TEXTAREA|SELECT)$/.test(element.tagName) || element.isContentEditable)
}

function onKey(event: KeyboardEvent) {
  if (event.altKey || event.ctrlKey || event.metaKey || typing(event.target)) return
  if (event.code === 'KeyJ' || event.key === 'ArrowDown') {
    event.preventDefault()
    move(1)
  } else if (event.code === 'KeyK' || event.key === 'ArrowUp') {
    event.preventDefault()
    move(-1)
  } else if (event.key === 'Escape') {
    if (asking.value) asking.value = null
    else if (restoring.value) restoring.value = false
    else close()
  } else if (event.key === 'Enter') {
    // On a focused button Enter is its own click; elsewhere it confirms what is asked.
    if (
      (asking.value || restoring.value) &&
      !(event.target instanceof HTMLButtonElement || event.target instanceof HTMLAnchorElement)
    ) {
      event.preventDefault()
      if (asking.value) void confirm(asking.value)
      else void confirmRestore()
    }
  } else if (item.value && !busy.value && view.value === 'queue') {
    const decision = decisionOfKey(event.code)
    if (decision && available(item.value).some((d) => d.decision === decision)) {
      event.preventDefault()
      void ask(decision)
    }
  }
}

onMounted(() => {
  window.addEventListener('keydown', onKey)
  void load()
  void loadStats()
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div>
    <p v-if="pace" class="review__stats" data-testid="review-stats">{{ pace }}</p>
    <p v-if="view === 'queue'" class="review__keys" data-testid="review-keys">
      Клавиши: <kbd>J</kbd>/<kbd>K</kbd> — следующий и предыдущий, <kbd>A</kbd> — одобрить, <kbd>H</kbd> —
      скрыть, <kbd>D</kbd> — удалить, <kbd>Enter</kbd> — подтвердить, <kbd>Esc</kbd> — отмена.
    </p>
    <div class="review__views" role="group" aria-label="Что показать">
      <button
        type="button"
        class="review__button"
        :aria-pressed="view === 'queue'"
        :disabled="busy"
        @click="show('queue')"
      >
        Очередь
      </button>
      <button
        type="button"
        class="review__button"
        :aria-pressed="view === 'hidden'"
        :disabled="busy"
        data-testid="review-hidden"
        @click="show('hidden')"
      >
        Скрытые
      </button>
    </div>
    <!-- Above the list and the item, so a phone, which shows one of them, shows it too. -->
    <p v-if="message" class="review__message" role="status">{{ message }}</p>
    <div class="review" :class="{ 'review--open': item }">
      <div class="review__list">
        <p v-if="problem" class="review__muted" role="alert">{{ problem }}</p>
        <p v-if="items === undefined" class="review__muted">Загружаем…</p>
        <p v-else-if="items.length === 0 && !problem" class="review__muted">
          {{ view === 'hidden' ? 'Скрытых нет.' : 'Очередь пуста.' }}
        </p>
        <ul v-else-if="items.length > 0" class="review__items" data-testid="review-list">
          <li v-for="i in items" :key="i.id">
            <button
              type="button"
              class="review__item"
              :aria-current="i.id === selected ? 'true' : undefined"
              @click="open(i.id)"
            >
              <span class="review__head">
                <span class="review__kind"
                  >{{ kindOf(i) }}<template v-if="flagged(i)"> · помечен</template></span
                >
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
          <button type="button" class="review__back" @click="close">
            {{ view === 'hidden' ? '← К скрытым' : '← К очереди' }}
          </button>
          <h2 id="review-title" class="review__title">
            {{ kindOf(item) }} {{ view === 'hidden' ? 'скрыт' : 'на проверке' }}
          </h2>
        </header>
        <p v-if="flagged(item)" class="review__muted" data-testid="review-flagged">
          Помечен: опубликован и виден читателям, пока вы не решите.
        </p>
        <dl class="review__facts">
          <dt>Автор</dt>
          <dd>
            <span v-if="item.authorAccountId === guestAccount">Гость</span>
            <template v-else>
              <b v-if="author?.profile?.name || author?.profile?.nickname" data-testid="review-author">
                {{ author.profile.name || `@${author.profile.nickname}` }}
              </b>
              <a v-if="canSeeUsers" class="review__author-link" :href="userCardHash(item.authorAccountId)"
                >Карточка автора</a
              >
              <code v-else>{{ item.authorAccountId }}</code>
            </template>
          </dd>
          <template v-if="author">
            <dt>Аккаунт</dt>
            <dd>{{ author.createdAt ? `с ${when(author.createdAt)}` : 'удалён' }}</dd>
            <dt>Баны</dt>
            <dd data-testid="review-bans">
              {{ author.bans.length ? author.bans.map(banTitle).join(', ') : 'нет' }}
            </dd>
            <dt>Прошлые проверки</dt>
            <dd data-testid="review-tally">
              одобрено {{ author.decisions.approved ?? 0 }}, скрыто {{ author.decisions.hidden ?? 0 }},
              удалено
              {{ author.decisions.rejected ?? 0 }}
            </dd>
            <dt>Журнал</dt>
            <dd data-testid="review-history">
              санкций {{ author.history.filter((l) => l.action === 'applied').length }} из последних
              {{ author.history.length }} записей
            </dd>
          </template>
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
          <template v-if="item.mailing">
            <dt>Получателей</dt>
            <dd data-testid="review-mailing">
              {{ item.mailing.recipients }}, с {{ when(item.mailing.firstSentAt) }} по
              {{ when(item.mailing.lastSentAt) }}
            </dd>
          </template>
          <template v-if="item.contentKind !== 'image' && !isMailing(item)">
            <dt>Пост</dt>
            <dd>
              <code>{{ item.postId }}</code>
            </dd>
          </template>
        </dl>
        <template v-if="item.contentKind === 'image'">
          <h3 class="review__subtitle">Изображение</h3>
          <!-- A copy re-encoded by the API as a data: address: the panel's policy allows no other image origin. -->
          <img
            v-if="image"
            class="review__image"
            data-testid="review-image"
            :src="image"
            alt="Изображение на проверке"
          />
          <p v-else class="review__muted">Изображение недоступно.</p>
        </template>
        <h3 class="review__subtitle">Текст</h3>
        <!-- Text interpolation only: the text is escaped, never parsed as HTML. -->
        <p class="review__text" data-testid="review-text">{{ text }}</p>

        <template v-if="view === 'hidden'">
          <div v-if="restoring" class="review__confirm" role="group" aria-label="Подтверждение">
            <p class="review__question">
              Вернуть: комментарий увидят читатели, решение попадёт в журнал, автор получит уведомление?
            </p>
            <div class="review__actions">
              <button
                ref="confirmButton"
                type="button"
                class="review__button review__button--primary"
                :disabled="busy"
                @click="confirmRestore"
              >
                Да, вернуть
              </button>
              <button type="button" class="review__button" :disabled="busy" @click="restoring = false">
                Отмена
              </button>
            </div>
          </div>
          <div v-else-if="item.contentKind === 'comment'" class="review__actions">
            <button type="button" class="review__button review__button--primary" @click="askRestore">
              Вернуть
            </button>
          </div>
          <p v-else class="review__muted" data-testid="review-hidden-post">
            Скрытый пост возвращают на странице санкций поста.
          </p>
        </template>
        <div v-else-if="asking" class="review__confirm" role="group" aria-label="Подтверждение">
          <p class="review__question">{{ question(item, asking) }}</p>
          <div class="review__actions">
            <button
              ref="confirmButton"
              type="button"
              class="review__button"
              :class="asking === 'approve' ? 'review__button--primary' : 'review__button--danger'"
              :disabled="busy"
              @click="confirm(asking)"
            >
              Да, {{ decisionTitle(item, asking).toLowerCase() }}
            </button>
            <button type="button" class="review__button" :disabled="busy" @click="asking = null">
              Отмена
            </button>
          </div>
        </div>
        <div v-else class="review__actions">
          <button
            v-for="d in available(item)"
            :key="d.decision"
            type="button"
            class="review__button"
            :class="d.decision === 'approve' ? 'review__button--primary' : 'review__button--danger'"
            :aria-keyshortcuts="d.key"
            @click="ask(d.decision)"
          >
            {{ decisionTitle(item, d.decision) }}
          </button>
        </div>
      </article>
    </div>
  </div>
</template>

<style scoped>
.review {
  display: grid;
  grid-template-columns: minmax(0, var(--size-aside)) minmax(0, 1fr);
  gap: var(--space-6);
  align-items: start;
}

.review__views {
  display: flex;
  gap: var(--space-2);
  margin: 0 0 var(--space-3);
}

.review__views [aria-pressed='true'] {
  font-weight: var(--font-weight-medium);
  border-color: currentcolor;
}

.review__muted {
  color: var(--color-muted);
}

.review__stats,
.review__keys {
  margin: 0 0 var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.review__keys kbd {
  font: inherit;
  font-weight: var(--font-weight-medium);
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

.review__author-link {
  color: var(--color-accent);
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
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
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

.review__image {
  display: block;
  max-width: 100%;
  max-height: 60vh;
  margin: 0 0 var(--space-5);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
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
