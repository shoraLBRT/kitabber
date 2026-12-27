<script setup lang="ts">
// One comment of the tree (E09-02, docs/ui/comments.md) and, nested under it, the replies that were read. The branch
// line beside the replies is the button that folds them; a folded branch leaves «Развернуть · N ответов». Replies a
// read left out come on «Показать ещё N ответов», with a skeleton line while they load and «Повторить» on a failure; on
// a phone «Открыть ветку (N) →» opens them on the branch's own screen instead (E09-06).
// «Ответить» opens the reply form under the comment (E09-03); a reply being sent is dimmed until the server keeps it.
// The person's own comment has the «…» menu (E09-05, ADR-0059): «Редактировать» opens its text in a form while the time
// lasts, «Удалить» asks first. A changed text is marked «изменено»; a deleted comment with replies is the stub
// «Комментарий удалён», with no author, no text and no actions, over its replies. «Нравится» with the count stands
// before «Ответить» (E10-01). The time links to the comment itself (E09-07, ADR-0107), «Скопировать ссылку» in the menu
// copies that link, and the comment a link named is highlighted. Its pictures and video follow the text (E09-10,
// CommentAttachments); a deleted or folded comment shows none. A guest comment from the channel's discussion group in
// Telegram (E19-14, FR-TG-6, ADR-0248) carries the mark «из Telegram» after its author, whose name leads to the
// Telegram profile (or, without a public username, to the message); it takes no reply and no reaction.
import { Pin } from 'lucide-vue-next'
import { computed, inject, ref, watch } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import CommentEdit from './CommentEdit.vue'
import CommentAttachments from './CommentAttachments.vue'
import ReactionRow from '../reactions/ReactionRow.vue'
import type { ReactionKind } from '../../api/reactions'
import CommentForm from './CommentForm.vue'
import CommentMenu from './CommentMenu.vue'
import TelegramMark from '../post/TelegramMark.vue'
import { blogPath, blogTitle } from '../../api/profiles'
import { canReply, repliesText, type CommentNode } from '../../api/comments'
import { commentMenuItems } from '../../utils/comment-menu'
import { commentTreeKey } from './context'
import { bookmarksKey } from '../../composables/useBookmarks'
import { noBookmark } from '../../api/bookmarks'
import { dateTimeFormat, t } from '../../i18n'
import { isolateRtlText } from '../../utils/bidi'
import { useBottomFormState } from '../../composables/useBottomForm'
import { keepFocus } from '../../utils/focus'
import { commentTextParts } from '../../utils/comment-mentions'
import { useToast } from '../../composables/useToast'

const props = defineProps<{ node: CommentNode }>()

const tree = inject(commentTreeKey)!
// The person's bookmarks (E10-07, ADR-0113): «В закладки» in the menu; none outside the app (a test of the tree alone).
const bookmarks = inject(bookmarksKey, null)
const expanded = ref(true)
const toast = useToast()

const comment = computed(() => props.node.comment)
// A mention is drawn from the blog's id with its current name (E09-11, ADR-0165).
const textParts = computed(() => commentTextParts(comment.value.text, comment.value.mentions ?? {}))
const sending = computed(() => tree.pending.value[comment.value.id] === true)
const replying = ref(tree.resume.value === props.node.comment.id)
// Held by the antispam (E15-23a, ADR-0183): only its author sees it, marked «На проверке»; until a moderator decides it
// takes no reply, no change and no menu — the API would not find it.
const underReview = computed(() => comment.value.underReview === true && !comment.value.deleted)
const replyable = computed(
  () =>
    !sending.value &&
    !underReview.value &&
    !tree.closed.value &&
    canReply(comment.value, tree.maxDepth.value),
)
const editing = ref(false)
// A comment of an author the reader blocked comes folded, with «Показать» (E11-06, ADR-0091).
const revealed = ref(false)
const folded = computed(() => comment.value.authorBlocked && !comment.value.deleted && !revealed.value)
// Someone else's comment has «Заблокировать автора» in the menu for a signed-in reader (E11-06): once blocked, every
// comment of that author in the tree folds.
// The permanent link of the comment (E09-07, ADR-0107): its time leads there and the menu copies it.
const link = computed(() => (sending.value ? null : (tree.commentLink.value?.(comment.value.id) ?? null)))
// The comment a link named stands out (E09-07).
const highlighted = computed(() => tree.highlighted.value === comment.value.id)
// New since the previous opening (E09-08, ADR-0109): an accent edge with no ground and «новый» after the time.
const fresh = computed(() => tree.fresh.value[comment.value.id] === true && !comment.value.deleted)
const ownComment = computed(() => tree.own.value[comment.value.id] === true)
const menuItems = computed(() =>
  sending.value || underReview.value
    ? []
    : commentMenuItems(
        comment.value,
        ownComment.value,
        // Only one's own has a time to change it: the others are not drawn again every half minute.
        ownComment.value ? tree.now.value : 0,
        tree.canBlock.value,
        link.value !== null,
        // A placeholder: the comment's own state is read by its menu only once it opens, so a tree of 1000 comments
        // does no bookmark work per comment.
        bookmarks ? noBookmark : null,
        tree.postAuthor.value,
        tree.moderator.value,
        tree.erasesGuests.value,
      ),
)
const bookmarkOf = bookmarks ? () => bookmarks.of('comment', comment.value.id) : null
const profile = computed(() =>
  comment.value.authorAccountId ? tree.authors.value.get(comment.value.authorAccountId) : undefined,
)
// A guest comment names its outside author (FR-TG-6); a native one its blog, once the profile is read; the own comment
// being sent is «Вы» (the page does not know its own account, FR-ID).
const name = computed(() =>
  comment.value.guest
    ? comment.value.guest.name
    : profile.value
      ? blogTitle(profile.value)
      : sending.value
        ? t('comments.you')
        : t('common.author'),
)
const blockable = computed(() =>
  comment.value.authorAccountId ? { accountId: comment.value.authorAccountId, name: name.value } : null,
)

// «Нравится» (E10-01, ADR-0061): on a native comment that is kept and not deleted; a guest comment takes no likes, and
// the person's own comment only shows its count.
const likeShown = computed(
  () =>
    tree.likes.value !== null &&
    !sending.value &&
    !underReview.value &&
    !comment.value.deleted &&
    comment.value.kind === 'native',
)
// The row of reactions (E10-02, E10-03, ReactionRow): the set to choose from, live counts from the post's topic.
const reactions = computed(() => tree.likes.value?.reactions('comment', comment.value.id) ?? [])
const chooseReaction = (kind: ReactionKind) => tree.likes.value?.choose('comment', comment.value.id, kind)
const likeBusy = computed(() => tree.likes.value?.isBusy('comment', comment.value.id) === true)

// What a press takes away with its own button gives the focus to what comes in its place (E02-11, keepFocus).
const item = ref<HTMLElement>()

// Pinned to the bottom of a phone (E09-16, ADR-0226), the form leaves «Ответить» where it was: a press goes to the field.
const form = ref<InstanceType<typeof CommentForm>>()
const { pinned: pinnedForm } = useBottomFormState()
const replyButton = computed(
  () => replyable.value && (!replying.value || pinnedForm.value === comment.value.id),
)

function startReply() {
  if (replying.value) form.value?.focus()
  else if (tree.signedIn.value) replying.value = true
  else tree.signIn(comment.value.id)
}

// A reply sent goes into this branch, shown; a reply that failed opens the form again with its text.
function closeReply() {
  replying.value = false
  expanded.value = true
  void keepFocus(item.value, ':scope > .comment__actions > .comment__link')
}

// The line that folds the branch and «Развернуть» take each other's place, so the focus goes over with the press.
function fold(away: boolean) {
  expanded.value = !away
  void keepFocus(item.value, away ? ':scope > .comment__link' : ':scope > .comment__branch > .comment__line')
}

function closeEdit() {
  editing.value = false
  void keepFocus(item.value, ':scope > .comment__head .comment-menu button')
}

function reveal() {
  revealed.value = true
  void keepFocus(item.value, ':scope > .comment__head a')
}
watch(
  () => tree.failures.value[comment.value.id],
  (failure) => {
    if (failure) replying.value = true
  },
)
const branch = computed(() => tree.branches.value[comment.value.id])
const titleId = computed(() => `comment-${comment.value.id}`)
// On a phone the replies a read left out open on the branch's own screen (E09-06): the text keeps its width there.
const branchLink = computed(() => tree.branchLink.value?.(comment.value.id) ?? null)

function remove() {
  return tree.remove(comment.value.id)
}

// The post's author deletes the comment with every reply under it (E09-13, ADR-0184).
function removeThread() {
  return tree.removeThread(comment.value.id)
}

// The post's author pins the comment at the top or takes the pin off (E09-12, ADR-0167), and is told how it went.
async function pin(pinned: boolean) {
  const done = await tree.pin(comment.value.id, pinned)
  if (done) toast.show(t(pinned ? 'comments.pinDone' : 'comments.unpinDone'), { tone: 'success' })
  else toast.show(t(pinned ? 'comments.pinFailed' : 'comments.unpinFailed'), { tone: 'error' })
}

const time = computed(() => timeFormat.format(new Date(comment.value.createdAt)))
</script>

<script lang="ts">
// One for every comment: making it costs more than the rest of the setup (#449).
const timeFormat = dateTimeFormat({
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
})
</script>

<template>
  <li
    ref="item"
    class="comment"
    :class="{ 'comment--sending': sending, 'comment--highlighted': highlighted, 'comment--new': fresh }"
    :aria-level="comment.depth"
    :aria-labelledby="titleId"
    :aria-busy="sending ? 'true' : undefined"
    data-testid="comment"
    :data-comment-id="comment.id"
    :data-highlighted="highlighted ? 'true' : undefined"
    :data-new="fresh ? 'true' : undefined"
  >
    <p v-if="comment.deleted" :id="titleId" class="comment__deleted" data-testid="comment-deleted">
      {{ t('comments.deleted') }}
    </p>
    <div v-else class="comment__head">
      <UiAvatar
        :name="name"
        :src="profile?.avatarUrl ?? undefined"
        :sources="profile?.avatarSources"
        size="sm"
        decorative
      />
      <NuxtLink
        v-if="profile"
        :id="titleId"
        :to="blogPath(profile)"
        class="comment__author"
        data-testid="comment-author"
        >{{ name }}</NuxtLink
      >
      <a
        v-else-if="comment.guest?.url"
        :id="titleId"
        :href="comment.guest.url"
        class="comment__author"
        rel="nofollow ugc noopener noreferrer"
        target="_blank"
        data-testid="comment-author"
        >{{ name }}</a
      >
      <span v-else :id="titleId" class="comment__author" data-testid="comment-author">{{ name }}</span>
      <TelegramMark v-if="comment.kind === 'guest'" class="comment__telegram" />
      <span v-if="sending" class="comment__time" data-testid="comment-sending">{{
        t('comments.sending')
      }}</span>
      <NuxtLink
        v-else-if="link"
        :to="link"
        class="comment__time comment__permalink"
        :aria-label="t('comments.permalink', { time })"
        data-testid="comment-permalink"
        ><time :datetime="comment.createdAt">{{ time }}</time></NuxtLink
      >
      <time v-else class="comment__time" :datetime="comment.createdAt">{{ time }}</time>
      <span
        v-if="comment.editedAt && !sending"
        class="comment__time"
        :title="t('comments.editedAt', { time: timeFormat.format(new Date(comment.editedAt)) })"
        data-testid="comment-edited"
        >{{ t('comments.edited') }}</span
      >
      <span v-if="fresh" class="comment__new" data-testid="comment-new">{{ t('comments.fresh') }}</span>
      <span v-if="comment.pinned && !comment.deleted" class="comment__pinned" data-testid="comment-pinned"
        ><Pin class="comment__pinned-icon" aria-hidden="true" />{{ t('comments.pinned') }}</span
      >
      <span
        v-if="underReview"
        class="comment__review"
        :title="t('comments.underReviewHint')"
        data-testid="comment-under-review"
        >{{ t('comments.underReview') }}</span
      >
      <CommentMenu
        v-if="menuItems.length > 0"
        :items="menuItems"
        :remove="remove"
        :remove-thread="removeThread"
        :author="blockable"
        :link="link"
        :bookmark="bookmarkOf"
        :phone="tree.phone.value"
        @edit="editing = true"
        @blocked="blockable && tree.blocked(blockable.accountId)"
        @bookmark="bookmarks?.toggle('comment', comment.id)"
        @pin="pin"
        @moderate="(kind) => tree.moderate(comment.id, kind)"
      />
    </div>
    <CommentEdit
      v-if="editing && !comment.deleted"
      :comment-id="comment.id"
      :text="comment.text"
      :mentions="comment.mentions"
      @close="closeEdit"
    />
    <p v-else-if="folded" class="comment__folded" data-testid="comment-folded">
      {{ t('comments.blockedAuthor') }}
      <button type="button" class="comment__link" data-testid="comment-reveal" @click="reveal">
        {{ t('comments.show') }}
      </button>
    </p>
    <p
      v-else-if="!comment.deleted && comment.text"
      class="comment__text"
      data-testid="comment-text"
      dir="auto"
    >
      <template v-for="(part, index) in textParts" :key="index"
        ><NuxtLink
          v-if="part.kind === 'mention' && part.href"
          :to="part.href"
          class="comment__mention"
          data-testid="comment-mention-link"
          >{{ part.label }}</NuxtLink
        ><span v-else-if="part.kind === 'mention'" class="comment__mention comment__mention--gone">{{
          part.label
        }}</span
        ><template v-else>{{ isolateRtlText(part.text) }}</template></template
      >
    </p>
    <CommentAttachments
      v-if="!comment.deleted && !folded && (comment.attachments?.length ?? 0) > 0"
      :attachments="comment.attachments"
    />
    <div v-if="(likeShown || replyButton) && !editing && !folded" class="comment__actions">
      <ReactionRow
        v-if="likeShown"
        :reactions="reactions"
        :pressable="!ownComment"
        :busy="likeBusy"
        :hint="ownComment ? t('comments.ownLike') : undefined"
        variant="compact"
        testid="comment-like"
        :set="tree.likes.value?.set.value ?? null"
        :reactors-of="{ target: 'comment', id: comment.id }"
        @choose="chooseReaction"
        @open="tree.likes.value?.loadSet()"
      />
      <button
        v-if="replyButton"
        type="button"
        class="comment__link"
        data-testid="comment-reply"
        @click="startReply"
      >
        {{ t('comments.reply') }}
      </button>
    </div>
    <CommentForm v-if="replying" ref="form" :parent-id="comment.id" :to="name" @close="closeReply" />

    <div v-if="node.replies.length > 0 && expanded" class="comment__branch">
      <button
        type="button"
        class="comment__line"
        aria-expanded="true"
        :aria-label="t('comments.collapse', { replies: repliesText(comment.replies) })"
        data-testid="comment-collapse"
        @click="fold(true)"
      />
      <ul class="comment__replies">
        <CommentItem v-for="reply in node.replies" :key="reply.comment.id" :node="reply" />
      </ul>
    </div>
    <button
      v-else-if="node.replies.length > 0"
      type="button"
      class="comment__link"
      aria-expanded="false"
      data-testid="comment-expand"
      @click="fold(false)"
    >
      {{ t('comments.expand', { replies: repliesText(comment.replies) }) }}
    </button>

    <p v-if="node.hidden > 0 && expanded && branchLink" class="comment__more">
      <NuxtLink
        :to="branchLink"
        class="comment__link"
        :aria-label="t('comments.openBranchLabel', { replies: repliesText(node.hidden) })"
        data-testid="comment-open-branch"
        >{{ t('comments.openBranch', { count: node.hidden }) }}</NuxtLink
      >
    </p>
    <template v-else-if="node.hidden > 0 && expanded">
      <div
        v-if="branch === 'loading'"
        class="comment__skeleton"
        aria-busy="true"
        data-testid="comment-more-loading"
      >
        <span class="visually-hidden" role="status">{{ t('comments.repliesLoading') }}</span>
      </div>
      <p v-else class="comment__more">
        <span v-if="branch === 'error'" class="comment__failed" role="alert">{{
          t('comments.repliesFailed')
        }}</span>
        <button type="button" class="comment__link" data-testid="comment-more" @click="tree.more(comment.id)">
          {{
            branch === 'error'
              ? t('common.retry')
              : t('comments.moreReplies', { replies: repliesText(node.hidden) })
          }}
        </button>
      </p>
    </template>
  </li>
</template>

<style scoped>
.comment {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
  /* Brought into view by a link or «К следующему новому»: below the site's header and that button. */
  scroll-margin-top: calc(var(--space-16) + env(safe-area-inset-top) + var(--size-touch) + var(--space-4));
}

/* A deep reply on a narrow phone leaves little room: the date and the marks go under the name, which keeps its line. */
.comment__head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0 var(--space-2);
  min-width: 0;
}

.comment__author {
  min-width: 0;
  max-width: calc(100% - var(--space-8) - var(--space-2));
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
  text-decoration: none;
}

a.comment__author:hover {
  text-decoration: underline;
}

.comment__time {
  flex: none;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.comment__head .comment__telegram {
  font-size: var(--font-size-sm);
}

.comment__permalink {
  display: inline-flex;
  align-items: center;
  min-height: var(--space-6);
  text-decoration: none;
}

.comment__permalink:hover {
  color: var(--color-text);
  text-decoration: underline;
}

/* The comment a link named (E09-07): its own lines, not its replies, on a tinted ground with an accent edge. */
.comment--highlighted
  > :is(.comment__head, .comment__text, .comment__deleted, .comment__folded, .comment__actions) {
  border-radius: var(--radius-sm);
  background: var(--color-surface-subtle);
  box-shadow:
    0 0 0 var(--space-1) var(--color-surface-subtle),
    calc(-1 * var(--space-1)) 0 0 var(--space-1) var(--color-accent);
}

/*
 * New since the previous opening (E09-08, ADR-0109): an accent edge beside its own lines on the page's own ground,
 * and «новый» — unlike the tinted ground of the comment a link named (E09-07), which wins when both apply.
 */
.comment--new:not(.comment--highlighted)
  > :is(.comment__head, .comment__text, .comment__folded, .comment__actions) {
  box-shadow: calc(-1 * var(--space-1)) 0 0 0 var(--color-accent);
}

.comment__new {
  color: var(--color-accent);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

/* Pinned by the post's author (E09-12, ADR-0167): a muted mark with a pin after the time. */
.comment__pinned {
  display: inline-flex;
  align-items: center;
  gap: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

/* Held by the antispam (E15-23a, ADR-0183): a muted mark only its author sees. */
.comment__review {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.comment__pinned-icon {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
}

.comment__folded {
  margin: 0;
  color: var(--color-muted);
}

.comment__deleted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-style: italic;
}

.comment--sending .comment__text {
  color: var(--color-muted);
}

.comment__actions {
  display: flex;
  align-items: center;
  gap: var(--space-3);
}

.comment__text {
  margin: 0;
  font-size: var(--font-size-md);
  overflow-wrap: anywhere;
  white-space: pre-line;
}

/* The replies sit one indent to the right; the line on the left of the indent folds them. */
/* A mention (ADR-0165): the blog's current name; a blog that is gone is plain muted text. */
.comment__mention {
  color: var(--color-accent);
  text-decoration: none;
}

.comment__mention--gone {
  color: var(--color-muted);
}

.comment__branch {
  display: flex;
  min-width: 0;
  margin-top: var(--space-2);
}

.comment__line {
  flex: none;
  width: var(--space-8);
  padding: 0;
  border: 0;
  background: linear-gradient(var(--color-border), var(--color-border)) center / var(--size-border) 100%
    no-repeat;
  cursor: pointer;
}

.comment__line:hover {
  background-image: linear-gradient(var(--color-muted), var(--color-muted));
}

.comment__line:focus-visible {
  outline: var(--size-border) solid var(--color-accent);
  outline-offset: calc(-1 * var(--size-border));
}

.comment__replies {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
  margin: 0;
  padding: 0;
  list-style: none;
}

.comment__more {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  margin: 0;
  padding-left: var(--space-8);
}

.comment__link {
  align-self: flex-start;
  min-height: var(--space-6);
  padding: 0;
  border: 0;
  background: none;
  color: var(--color-accent);
  font: inherit;
  font-size: var(--font-size-sm);
  cursor: pointer;
}

a.comment__link {
  text-decoration: none;
}

.comment__link:hover {
  text-decoration: underline;
}

.comment__failed {
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.comment__skeleton {
  width: 40%;
  height: var(--space-4);
  margin-left: var(--space-8);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

@media (max-width: 639px) {
  .comment__line {
    width: var(--space-4);
  }

  .comment__more {
    padding-left: var(--space-4);
  }

  .comment__skeleton {
    margin-left: var(--space-4);
  }
}
</style>
