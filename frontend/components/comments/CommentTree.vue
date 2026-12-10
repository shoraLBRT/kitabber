<script setup lang="ts">
// The comments under a post (E09-02, FR-COMMENT, docs/ui/comments.md): the heading with their number and the tree of
// nested lists, a level per `aria-level`. States: a skeleton of three comments while the tree loads, a failure with
// «Повторить» (the post above stays), no comments yet, and the tree. The form to write a comment (E09-03) stands
// above the tree once it is read, open when there is none yet. Next to the heading, «Популярные | По дате» (E09-04,
// ADR-0058) picks the order of the threads; it stays while the tree is read again and is gone only when there are no
// comments to order. The person's own comments (`own`) take the «…» menu with «Редактировать» and «Удалить» (E09-05,
// ADR-0059); `edit` and `remove` do the work and answer how it went. On a phone a branch deeper than one read opens on
// its own screen (`branchLink`, E09-06); that screen draws the same tree for one branch (`branch`), without the
// heading, the order and the form under the post, and says so when the branch is gone. The comment a link named stands
// out (highlighted, E09-07). The comments new since the previous opening are marked «новый» (`fresh`, E09-08,
// ADR-0109), and «К следующему новому · N» stays under the site's header while the comments are on screen. Those others
// write meanwhile wait behind «N новых» (E09-09, ADR-0112), which floats there too and takes no room: the tree does
// not move when it comes. Who moderates the comments (`moderator`, E15-04b, ADR-0225) has the moderator's items in the
// menus, and the slot `moderation` above the tree holds what was hidden. A long tree is drawn in parts, `aria-busy` until
// it is whole (#449, ADR-0235, useGradualTree); `whenDrawn` waits for one comment of it. When guest comments from
// Telegram are among them, «Все | С платформы | Из Telegram» (E19-14, ADR-0248) shows them together or apart.
import { computed, onBeforeUnmount, onMounted, provide, ref, toRef } from 'vue'
import { ArrowDown, ArrowUp } from 'lucide-vue-next'
import UiButton from '../ui/UiButton.vue'
import CommentForm from './CommentForm.vue'
import CommentItem from './CommentItem.vue'
import {
  commentCount,
  commentOrigins,
  commentSorts,
  commentsOfOrigin,
  hasGuestComments,
  type CommentOrigin,
  type CommentSort,
  type CommentsState,
} from '../../api/comments'
import type { CommentModerationKind } from '../../api/comment-moderation'
import type { Profile } from '../../api/profiles'
import type { Likes } from '../../composables/useLikes'
import { useGradualTree } from '../../composables/useGradualTree'
import { phoneQuery, useMediaQuery } from '../../composables/useMediaQuery'
import { commentTreeKey, type BranchStatus, type CommentFailure, type FormTarget } from './context'
import { formatNumber, t } from '../../i18n'
import {
  uploadCommentFile,
  type AttachmentKind,
  type AttachmentUpload,
  type CommentAttachmentDraft,
} from '../../utils/comment-attachments'
import { bffGifs, type GifOperations } from '../../utils/gifs'
import { bffCommentMentions, type CommentMentionSource } from '../../api/comment-mentions'

const props = withDefaults(
  defineProps<{
    postId: string
    signedIn: boolean
    state: CommentsState
    authors: ReadonlyMap<string, Profile | null>
    branches: Readonly<Record<string, BranchStatus>>
    pending?: Readonly<Record<string, true>>
    failures?: Readonly<Record<FormTarget, CommentFailure>>
    resume?: FormTarget | null
    sort?: CommentSort
    own?: Readonly<Record<string, true>>
    edit?: (id: string, text: string) => Promise<string | null>
    remove?: (id: string) => Promise<boolean>
    /** The reader wrote the post (E09-12, ADR-0167): the comments' menus offer «Закрепить» and «Открепить». */
    postAuthor?: boolean
    pin?: (id: string, pinned: boolean) => Promise<boolean>
    /** Deletes a comment with every reply under it (E09-13, ADR-0184): the post's author's «Удалить ветку». */
    removeThread?: (id: string) => Promise<boolean>
    /** The reader moderates the comments (E15-04b): others' ones take the moderator's items. */
    moderator?: boolean
    /** The reader moderates the platform (E19-18): a guest comment takes «Удалить по запросу автора». */
    erasesGuests?: boolean
    /** Where a deep branch opens on its own screen (a phone, E09-06); `null` reads it in place. */
    branchLink?: ((commentId: string) => string) | null
    /** The tree is one branch on its own screen (E09-06): no heading, no order, no form under the post. */
    branch?: boolean
    /** The comments' likes (E10-01); `null` shows no «Нравится». */
    likes?: Likes | null
    /** The reader may block the authors of others' comments from their menus (E11-06, ADR-0091). */
    canBlock?: boolean
    /** The comment a link named (E09-07, ADR-0107): it stands out once brought into view. */
    highlighted?: string | null
    /** The permanent link of a comment (E09-07): its time links there and «Скопировать ссылку» copies it. */
    commentLink?: ((commentId: string) => string) | null
    /** The comments new since the previous opening (E09-08, ADR-0109): each is marked «новый». */
    fresh?: Readonly<Record<string, true>>
    /** How many new comments «К следующему новому» has still to go to; none hides it. */
    freshLeft?: number
    /** How many comments others wrote meanwhile wait behind «N новых» (E09-09, ADR-0112); none hides it. */
    arrived?: number
    /** Uploads a file picked as a comment's attachment (E09-10); through the site's server by default. */
    upload?: (file: File, kind: AttachmentKind) => Promise<AttachmentUpload>
    /** The GIF search of the forms (E06-11); through the site's server by default, `null` shows no «GIF». */
    gifs?: GifOperations | null
    /** The forms' suggestion of mentions (E09-11); through the site's server by default, `null` offers none. */
    mentions?: CommentMentionSource | null
  }>(),
  {
    pending: () => ({}),
    failures: () => ({}),
    resume: null,
    sort: 'popular',
    own: () => ({}),
    edit: async () => t('comments.editFailed'),
    remove: async () => false,
    postAuthor: false,
    pin: async () => false,
    removeThread: async () => false,
    moderator: false,
    erasesGuests: false,
    branchLink: null,
    branch: false,
    likes: null,
    canBlock: false,
    highlighted: null,
    commentLink: null,
    fresh: () => ({}),
    freshLeft: 0,
    arrived: 0,
    upload: uploadCommentFile,
    gifs: () => bffGifs,
    mentions: () => bffCommentMentions,
  },
)

const emit = defineEmits<{
  retry: []
  sort: [sort: CommentSort]
  more: [commentId: string]
  send: [text: string, parentId: string | null, attachments: CommentAttachmentDraft[]]
  dismiss: [target: FormTarget]
  'sign-in': [target: FormTarget]
  blocked: [accountId: string]
  moderate: [id: string, kind: CommentModerationKind]
  'next-new': []
  'show-arrived': []
}>()

// The time the menus compare the end of the time to change a comment with: «Редактировать» goes once it is over.
const now = ref(Date.now())
let clock: ReturnType<typeof setInterval> | undefined
onMounted(() => {
  now.value = Date.now()
  clock = setInterval(() => (now.value = Date.now()), 30_000)
})
onBeforeUnmount(() => clearInterval(clock))

provide(commentTreeKey, {
  postId: toRef(props, 'postId'),
  phone: useMediaQuery(phoneQuery),
  signedIn: toRef(props, 'signedIn'),
  maxDepth: computed(() => (props.state.status === 'found' ? props.state.maxDepth : 0)),
  closed: computed(() => closed.value !== null),
  authors: toRef(props, 'authors'),
  branches: toRef(props, 'branches'),
  pending: toRef(props, 'pending'),
  failures: toRef(props, 'failures'),
  resume: toRef(props, 'resume'),
  branchLink: toRef(props, 'branchLink'),
  own: toRef(props, 'own'),
  likes: toRef(props, 'likes'),
  now,
  edit: (id, text) => props.edit(id, text),
  remove: (id) => props.remove(id),
  postAuthor: toRef(props, 'postAuthor'),
  pin: (id, pinned) => props.pin(id, pinned),
  removeThread: (id) => props.removeThread(id),
  moderator: toRef(props, 'moderator'),
  erasesGuests: toRef(props, 'erasesGuests'),
  moderate: (id, kind) => emit('moderate', id, kind),
  more: (commentId) => emit('more', commentId),
  send: (text, parentId, attachments) => emit('send', text, parentId, attachments),
  upload: (file, kind) => props.upload(file, kind),
  gifs: props.gifs,
  mentions: props.mentions,
  dismiss: (target) => emit('dismiss', target),
  signIn: (target) => emit('sign-in', target),
  canBlock: toRef(props, 'canBlock'),
  blocked: (accountId) => emit('blocked', accountId),
  highlighted: toRef(props, 'highlighted'),
  commentLink: toRef(props, 'commentLink'),
  fresh: toRef(props, 'fresh'),
})

const comments = computed(() => (props.state.status === 'found' ? props.state.comments : []))
// Why the reader may not write (E05-24, ADR-0150): the form gives way to the reason, the comments stay.
const closed = computed(() => (props.state.status === 'found' ? (props.state.closed ?? null) : null))
// Each reason in its own words (ADR-0166): the author's choice for the post, or the author's black list.
const closedText = {
  nobody: t('comments.closedNobody'),
  subscribers: t('comments.closedSubscribers'),
  blocked: t('comments.closedBlocked'),
} as const
// Guest comments and those written here, together or apart (E19-14): the choice is offered only once there are guests.
const origin = ref<CommentOrigin>('all')
const mixed = computed(() => !props.branch && hasGuestComments(comments.value))
const filtered = computed(() =>
  mixed.value ? commentsOfOrigin(comments.value, origin.value) : comments.value,
)
const { roots, shown, whole, whenDrawn } = useGradualTree(filtered)
defineExpose({ whenDrawn })
// The heading counts the comments that came meanwhile too, before they are shown (E09-09).
const count = computed(() => commentCount(comments.value) + props.arrived)
const sortable = computed(() => props.state.status !== 'found' || roots.value.length > 0)
</script>

<template>
  <section class="comments" aria-labelledby="comments-title" data-testid="comments">
    <div v-if="!branch" class="comments__head">
      <h2 id="comments-title" class="comments__title">
        {{ t('comments.title') }}
        <span
          v-if="state.status === 'found' && count > 0"
          class="comments__count"
          data-testid="comments-count"
          >{{ formatNumber(count) }}</span
        >
      </h2>
      <div
        v-if="sortable"
        class="comments__sort"
        role="group"
        :aria-label="t('comments.sortLabel')"
        data-testid="comments-sort"
      >
        <button
          v-for="option in commentSorts"
          :key="option.id"
          type="button"
          class="comments__sort-option"
          :aria-pressed="option.id === sort ? 'true' : 'false'"
          :data-testid="`comments-sort-${option.id}`"
          @click="emit('sort', option.id)"
        >
          {{ option.label }}
        </button>
      </div>
    </div>

    <slot name="moderation" />

    <div
      v-if="state.status === 'loading'"
      class="comments__loading"
      aria-busy="true"
      data-testid="comments-loading"
    >
      <span class="visually-hidden" role="status">{{ t('comments.loading') }}</span>
      <div v-for="n in 3" :key="n" class="comments__skeleton">
        <div class="comments__skeleton-mark" />
        <div class="comments__skeleton-lines">
          <div class="comments__skeleton-line" />
          <div class="comments__skeleton-line comments__skeleton-line--short" />
        </div>
      </div>
    </div>

    <div v-else-if="state.status === 'error'" class="comments__error" data-testid="comments-error">
      <p class="comments__muted" role="alert">{{ t('comments.loadFailed') }}</p>
      <UiButton variant="secondary" size="sm" @click="emit('retry')">{{ t('common.retry') }}</UiButton>
    </div>

    <p v-else-if="state.status === 'not-found'" class="comments__muted" data-testid="comments-not-found">
      {{ t('comments.branchNotFound') }}
    </p>

    <p v-else-if="state.status === 'blocked'" class="comments__muted" data-testid="comments-blocked">
      {{ t('comments.legallyBlocked') }}
    </p>

    <template v-else>
      <p
        v-if="!branch && closed"
        class="comments__closed"
        role="status"
        :data-closed="closed"
        data-testid="comments-closed"
      >
        {{ closedText[closed] }}
      </p>
      <CommentForm v-else-if="!branch" :inviting="comments.length === 0" />
      <div
        v-if="!branch"
        class="comments__arrived shell-sticky"
        aria-live="polite"
        data-testid="comments-arrived-bar"
      >
        <button
          v-if="arrived > 0"
          type="button"
          class="comments__arrived-button"
          :aria-label="t('comments.arrivedLabel', { count: arrived })"
          data-testid="comments-arrived"
          @click="emit('show-arrived')"
        >
          <ArrowUp class="comments__next-new-icon" aria-hidden="true" />
          {{ t('comments.arrived', { count: arrived }) }}
        </button>
      </div>
      <button
        v-if="freshLeft > 0 && roots.length > 0"
        type="button"
        class="comments__next-new shell-sticky"
        :aria-label="t('comments.nextNewLabel', { count: freshLeft })"
        data-testid="comments-next-new"
        @click="emit('next-new')"
      >
        <ArrowDown class="comments__next-new-icon" aria-hidden="true" />
        {{ t('comments.nextNew', { count: formatNumber(freshLeft) }) }}
      </button>
      <div
        v-if="mixed"
        class="comments__sort comments__origin"
        role="group"
        :aria-label="t('comments.originLabel')"
        data-testid="comments-origin"
      >
        <button
          v-for="option in commentOrigins"
          :key="option.id"
          type="button"
          class="comments__sort-option"
          :aria-pressed="option.id === origin ? 'true' : 'false'"
          :data-testid="`comments-origin-${option.id}`"
          @click="origin = option.id"
        >
          {{ option.label }}
        </button>
      </div>
      <p v-if="roots.length === 0" class="comments__muted" data-testid="comments-empty">
        {{ comments.length > 0 ? t('comments.originEmpty') : t('comments.empty') }}
      </p>
      <ul v-else class="comments__tree" :aria-busy="whole ? undefined : 'true'" data-testid="comment-tree">
        <CommentItem v-for="root in shown" :key="root.comment.id" :node="root" />
      </ul>
    </template>
  </section>
</template>

<style scoped>
.comments {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

/* «К следующему новому» (E09-08): it stays under the site's header while the comments are scrolled through. */
.comments__next-new {
  position: sticky;
  /* Higher while the phone header is hidden (E08-14, ADR-0111). */
  top: calc(var(--shell-header-offset, calc(var(--space-16) + env(safe-area-inset-top))) + var(--space-2));
  transition: top 0.2s ease;
  z-index: 5;
  display: inline-flex;
  align-items: center;
  align-self: flex-end;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: 0;
  border-radius: var(--radius-full);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font: inherit;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  box-shadow: 0 var(--space-1) var(--space-3) var(--color-shadow);
  cursor: pointer;
}

.comments__next-new:hover {
  background: var(--color-accent-hover);
}

/*
 * «N новых» (E09-09, ADR-0112): a bar of no height under the site's header, always there once the tree is read, so the
 * button that comes into it covers the comments instead of pushing them down; the negative margin takes back the gap
 * of the column. It stands at the left, «К следующему новому» at the right.
 */
.comments__arrived {
  position: sticky;
  top: calc(var(--shell-header-offset, calc(var(--space-16) + env(safe-area-inset-top))) + var(--space-2));
  transition: top 0.2s ease;
  z-index: 6;
  display: flex;
  height: 0;
  margin-bottom: calc(-1 * var(--space-4));
  overflow: visible;
}

/*
 * The empty bar does not glide after the header: a moving sticky box lays the whole page out again on every frame of
 * the transition, which on a tree of 1000 comments takes a fold or a press past a second (#447).
 */
.comments__arrived:empty {
  transition: none;
}

@media (prefers-reduced-motion: reduce) {
  .comments__next-new,
  .comments__arrived {
    transition: none;
  }
}

.comments__arrived-button {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: 0;
  border-radius: var(--radius-full);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font: inherit;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  box-shadow: 0 var(--space-1) var(--space-3) var(--color-shadow);
  cursor: pointer;
}

.comments__arrived-button:hover {
  background: var(--color-accent-hover);
}

.comments__next-new-icon {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
}

.comments__head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2) var(--space-4);
}

.comments__sort {
  display: flex;
  gap: var(--space-1);
  padding: var(--space-1);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

/* On a narrow phone the choices go to a second line rather than break their words. */
.comments__origin {
  flex-wrap: wrap;
  align-self: flex-start;
}

.comments__origin .comments__sort-option {
  white-space: nowrap;
}

.comments__sort-option {
  min-height: var(--space-8);
  padding: var(--space-1) var(--space-3);
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-muted);
  font: inherit;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  cursor: pointer;
}

.comments__sort-option:hover {
  color: var(--color-text);
}

.comments__sort-option[aria-pressed='true'] {
  background: var(--color-surface);
  color: var(--color-text);
}

.comments__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.comments__count {
  color: var(--color-muted);
  font-weight: var(--font-weight-medium);
}

.comments__muted {
  margin: 0;
  color: var(--color-muted);
}

.comments__closed {
  margin: 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.comments__error {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--space-2);
}

.comments__tree {
  display: flex;
  flex-direction: column;
  gap: var(--space-5);
  margin: 0;
  padding: 0;
  list-style: none;
}

.comments__loading {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.comments__skeleton {
  display: flex;
  gap: var(--space-2);
}

.comments__skeleton-mark {
  flex: none;
  width: var(--space-8);
  height: var(--space-8);
  border-radius: 50%;
  background: var(--color-surface-subtle);
}

.comments__skeleton-lines {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-2);
}

.comments__skeleton-line {
  height: var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.comments__skeleton-line--short {
  width: 60%;
}
</style>
