<script setup lang="ts">
// The floating action panel of the post page (E07-04, FR-POST, docs/ui/post.md, ADR-0050): «Нравится», «Комментарии»
// and «Поделиться» in a toolbar that sticks to the bottom of the window within the post's column while the post is
// read, and on a phone (below 925 px, where the bottom bar is) right above the bottom bar. «Нравится» (E10-01,
// ADR-0061) puts and takes back the like, with the count beside it, as the first chip of the row of reactions (E10-03,
// ReactionRow: most popular first, the own one marked, live counts); the whole set opens over it by hovering, a long
// press on a phone or «Выбрать реакцию», and choosing in it changes the reaction (E10-02, ADR-0101). On one's own post
// and on a draft the row only shows the counts. A guest's press opens the sign-in window (useLikes). «Комментарии» leads to the comments under the post
// (#comments; the tree is E09-02). «В закладки» (E10-07, ADR-0113, BookmarkButton) keeps the published post in the
// person's bookmarks; its author sees how many people keep it. «Поделиться» (E07-07, ADR-0103, PostShare) opens the phone's system share menu, or
// a list with copying the canonical link and the social networks. The arrow keys move between the buttons, as in a
// toolbar. A long read with a table of contents (E07-15, ADR-0154) has «Оглавление», which opens it in a sheet;
// from 1240 px the table stands in the right column instead and the button is not shown.
// While the comment form is pinned to the bottom of a phone (E09-16) it stands where it is in the page, not over it.
import { computed } from 'vue'
import { useBottomFormState } from '../../composables/useBottomForm'
import { MessageCircle, TableOfContents } from 'lucide-vue-next'
import type { Likes } from '../../composables/useLikes'
import type { Bookmarks } from '../../composables/useBookmarks'
import BookmarkButton from '../bookmarks/BookmarkButton.vue'
import ReactionRow from '../reactions/ReactionRow.vue'
import PostShare from './PostShare.vue'
import type { ReactionKind } from '../../api/reactions'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    path: string
    /** The post's title for the share menu; `null` for a short post without one. */
    title?: string | null
    /** The published post's id; `null` for a draft, which takes no likes. */
    postId?: string | null
    /** The person's own post: the like is not theirs to put. */
    own?: boolean
    likes?: Likes | null
    /** The page's bookmarks (E10-07): «В закладки» on a published post; `null` shows none. */
    bookmarks?: Bookmarks | null
    /** The post has a table of contents: «Оглавление» opens it (`contents`). */
    contents?: boolean
  }>(),
  { title: null, postId: null, own: false, likes: null, bookmarks: null, contents: false },
)

defineEmits<{ contents: [] }>()

const { pinned: bottomForm } = useBottomFormState()

const bookmark = computed(() =>
  props.bookmarks && props.postId !== null ? props.bookmarks.of('post', props.postId) : null,
)
const bookmarkBusy = computed(
  () => props.postId !== null && props.bookmarks?.isBusy('post', props.postId) === true,
)

function pressBookmark() {
  if (props.postId !== null) props.bookmarks?.toggle('post', props.postId)
}

const reactions = computed(() =>
  props.likes && props.postId !== null ? props.likes.reactions('post', props.postId) : [],
)
const likable = computed(() => props.likes !== null && props.postId !== null && !props.own)
const likeBusy = computed(() => props.postId !== null && props.likes?.isBusy('post', props.postId) === true)

function choose(kind: ReactionKind) {
  if (likable.value && props.postId !== null) props.likes?.choose('post', props.postId, kind)
}

function move(event: KeyboardEvent) {
  const step = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0
  if (!step) return
  const bar = event.currentTarget as HTMLElement
  const items = [...bar.querySelectorAll<HTMLElement>('a, button:not(:disabled):not([role="menuitem"])')]
  const at = items.indexOf(document.activeElement as HTMLElement)
  if (at < 0) return
  event.preventDefault()
  items[(at + step + items.length) % items.length]!.focus()
}
</script>

<template>
  <div
    class="post-actions"
    :class="{ 'post-actions--still': bottomForm !== null }"
    role="toolbar"
    :aria-label="t('post.actions')"
    data-testid="post-actions"
    @keydown="move"
  >
    <ReactionRow
      :reactions="reactions"
      :pressable="likable"
      :busy="likeBusy"
      :hint="own ? t('post.ownLike') : undefined"
      variant="panel"
      testid="post-like"
      :set="likes?.set.value ?? null"
      :reactors-of="postId ? { target: 'post', id: postId } : null"
      @choose="choose"
      @open="likes?.loadSet()"
    />
    <a href="#comments" class="post-actions__item" data-testid="post-comments">
      <MessageCircle class="post-actions__icon" aria-hidden="true" />
      <span>{{ t('comments.title') }}</span>
    </a>
    <BookmarkButton
      v-if="bookmark"
      :state="bookmark"
      :busy="bookmarkBusy"
      variant="panel"
      testid="post-bookmark"
      @press="pressBookmark"
    />
    <button
      v-if="contents"
      type="button"
      class="post-actions__item post-actions__contents"
      data-testid="post-toc-open"
      @click="$emit('contents')"
    >
      <TableOfContents class="post-actions__icon" aria-hidden="true" />
      <span>{{ t('post.toc') }}</span>
    </button>
    <PostShare :path="path" :title="title" />
  </div>
</template>

<style scoped>
.post-actions {
  position: sticky;
  bottom: var(--space-4);
  z-index: 5;
  display: flex;
  align-self: center;
  gap: var(--space-1);
  padding: var(--space-1);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-full);
  background: var(--color-surface);
  box-shadow: 0 var(--space-1) var(--space-3) var(--color-shadow);
}

.post-actions__item {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: 0;
  border-radius: var(--radius-full);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-sm);
  text-decoration: none;
  cursor: pointer;
}

.post-actions__item:hover:not(:disabled) {
  background: var(--color-surface-subtle);
  color: var(--color-text);
}

.post-actions__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

/* The right column holds the table of contents from 1240 px (ADR-0154). */
@media (min-width: 1240px) {
  .post-actions__contents {
    display: none;
  }
}

/* The phone shell: above the fixed bottom bar (its height, its padding and border, the safe area). */
@media (max-width: 924px) {
  .post-actions {
    bottom: calc(
      var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-2) +
        env(safe-area-inset-bottom)
    );
  }
}

.post-actions--still {
  position: static;
}

/* Across the full width of a phone. */
@media (max-width: 639px) {
  .post-actions {
    align-self: stretch;
    justify-content: space-around;
    border-radius: var(--radius-lg);
  }

  .post-actions__item {
    padding: 0 var(--space-2);
  }

  /* Icons only, as docs/ui/post.md draws the phone: three labels are wider than 390 px and pushed the page sideways.
     The labels stay for screen readers. */
  .post-actions__item > span {
    position: absolute;
    width: var(--size-border);
    height: var(--size-border);
    overflow: hidden;
    clip-path: inset(50%);
    white-space: nowrap;
  }
}
</style>
