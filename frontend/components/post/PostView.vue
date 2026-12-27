<script setup lang="ts">
// The post page (FR-POST, docs/ui/post.md): the post found by the id of its address, with its header (E07-04,
// ADR-0050: the author's avatar and name leading to their blog, the topic when the post is in one, the date or
// «черновик»), its title (a short post has none), its blocks drawn by PostBlocks (E07-03) and the floating action
// panel PostActions; the «…» menu PostMenu in the header holds the author's or a reader's items (E07-05, ADR-0053).
// States: loading, not found, gone (taken off by its author, E07-08, ADR-0155), a failure with «Повторить», and the
// post; the author sees their post taken off as a draft marked «снят с публикации». Under the comments of a published
// post, its reposts and «Сделать репост» (E10-08, ADR-0117); a repost itself shows its text and leads to the original.
// A long read (E07-15, ADR-0154) shows its reading time in the header and, with at least three H2/H3 headings, a table
// of contents PostToc with the current section marked: in the shell's right column where it is shown (the default
// layout provides postTocKey), else in a sheet the action panel opens. A post edited after its first publication shows
// «изменено» by the date, the time of the last edit in its title (E07-09, ADR-0156); its author opens «История версий»
// (PostVersions) from the menu, and a version brought back is passed up (`updated`) for the page to show.
// «Редактировать» of the author's post, not a repost (E07-16, ADR-0157), passes up (`edit`) the editor's address:
// /write?post=<id> of a published post, /write?draft=<id> of a draft. A reply post (E07-10, ADR-0163) shows the post it
// answers as an embedded post's card over its title; a published post lists its replies under the comments
// (PostReplies), and «Ответить постом» of the menu and of that list opens the editor at /write?reply=<id>. What to read
// next closes the page (PostRecommendations, E07-12, ADR-0211).
// The co-author stands in the header after the author (E07-13, ADR-0232); the invited person answers above the post.
// «Подписаться» in the header (E11-03a, ADR-0227) follows the post's topic, or its author's blog without one.
import { computed, inject, nextTick, onBeforeUnmount, onMounted, provide, ref, watch } from 'vue'
import { postPreviewKey } from '../../utils/post-preview'
import VerifiedMark from '../blog/VerifiedMark.vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import SubscribeButton from '../blog/SubscribeButton.vue'
import CoAuthorDialog from './CoAuthorDialog.vue'
import CoAuthorInvitation from './CoAuthorInvitation.vue'
import ModerationWarning from './ModerationWarning.vue'
import TelegramMark from './TelegramMark.vue'
import TelegramAnnounceDialog from './TelegramAnnounceDialog.vue'
import {
  telegramAnnouncementApi,
  type TelegramAnnouncement,
  type TelegramAnnouncementApi,
} from '../../api/telegram-announcement'
import PostActions from './PostActions.vue'
import PostMenu from './PostMenu.vue'
import EmbeddedPostCard from './EmbeddedPostCard.vue'
import { replyEditorPath } from '../../api/replies'
import PostToc from './PostToc.vue'
import PostVersions from './PostVersions.vue'
import UiSheet from '../ui/UiSheet.vue'
import { hasHistory } from '../../api/post-versions'
import { statsPath } from '../../api/post-stats'
import { personName } from '../../api/co-author'
import { draftEditorPath } from '../../api/drafts'
import { postEditorPath } from '../../api/post-edit'
import {
  READING_LINE,
  activeHeading,
  goToHeading,
  hasToc,
  postTocKey,
  tocEntries,
} from '../../utils/post-toc'
import type { PostMenuFeatures, PostPinState } from '../../utils/post-menu'
import { blogPath, blogTitle } from '../../api/profiles'
import type { SanctionReason } from '../../api/topic-moderation'
import { isUnpublished, subsitePath, type Post, type PostLookup } from '../../api/posts'
import type { Likes } from '../../composables/useLikes'
import type { BlogSubscriptions } from '../../composables/useBlogSubscriptions'
import type { Bookmarks } from '../../composables/useBookmarks'
import { asideQuery, useMediaQuery } from '../../composables/useMediaQuery'
import { dateTimeFormat, t } from '../../i18n'
import { isolateRtlText } from '../../utils/bidi'
import PostBlocksPart from './PostBlocks.vue'
import PostCommentsPart from '../comments/PostComments.vue'
import PostRepostsSectionPart from './PostRepostsSection.vue'
import PostRecommendationsPart from './PostRecommendations.vue'
import PostRepliesPart from './PostReplies.vue'
import PostSummaryPart from './PostSummary.vue'
import PostAudioPart from './PostAudio.vue'
import { deferHydration } from '../../utils/deferred-hydration'

const props = defineProps<{
  state: PostLookup | { status: 'loading' }
  /** Where a guest signs in to read a post its author keeps from guests (E04-10, ADR-0128). */
  signInPath?: string
  /** The flags of the «…» menu's items (E07-05). */
  features?: PostMenuFeatures
  /** Deletes the post from the author's menu; see PostMenu. */
  remove?: () => Promise<boolean>
  /** Pins the author's post in their blog or takes the pin off (E04-07); see PostMenu. */
  pin?: (pinned: boolean) => Promise<boolean>
  /** Takes the author's published post off (E07-08); see PostMenu. */
  unpublish?: () => Promise<boolean>
  /** Whether the reader owns or moderates the post's topic (E11-09, ADR-0186): the menu offers the topic tools. */
  topicStaff?: boolean
  /** Pins the post at the top of its topic or takes the pin off (E11-09); see PostMenu. */
  topicPin?: (pinned: boolean) => Promise<boolean>
  /** Removes the post from its topic with a reason (E11-09); see PostMenu. */
  topicRemove?: (reason: string, note: string | null) => Promise<boolean>
  /** The reasons a moderator gives (E11-09); see PostMenu. */
  loadReasons?: () => Promise<SanctionReason[] | null>
  /**
   * The likes of the published post and of its comments (E10-01), read once by the page for the action panel and the
   * tree; without them «Нравится» is shown and disabled.
   */
  likes?: Likes | null
  /** The bookmarks of the published post and of its comments (E10-07); without them no «В закладки» is shown. */
  bookmarks?: Bookmarks | null
  /** The person's subscriptions (E11-03a): «Подписаться» in the header of a published post; without them none. */
  subscriptions?: BlogSubscriptions | null
  /**
   * The reader is signed in: someone else's post then offers «Заблокировать автора» (E11-06) and, once published,
   * «Скрыть» (E11-07) in its menu.
   */
  signedIn?: boolean
  /**
   * The preview of the author's draft (E05-23, ADR-0149): the same header, title and blocks, without the «…» menu, the
   * comments, the reposts and the action panel; its polls are not votable (postPreviewKey).
   */
  preview?: boolean
  /** The calls of «Анонсировать в Telegram» (E19-19); the site's server makes them by default. */
  announcementApi?: TelegramAnnouncementApi
}>()

provide(postPreviewKey, Boolean(props.preview))

const emit = defineEmits<{
  retry: []
  updated: [post: Post]
  /** The co-author or the invitation changed (E07-13): the post as it now is. */
  'co-author': [post: Post]
  edit: [address: string]
}>()

// A fixed time zone keeps the server and the browser on the same text, so hydration does not differ.
const dateFormat = dateTimeFormat({
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
  timeZone: 'UTC',
})

const found = computed(() => (props.state.status === 'found' ? props.state : null))

const repostOf = computed(() => found.value?.post.repostOfPostId ?? null)
// The post a reply answers (E07-10, ADR-0163); its card is among the embedded posts.
const replyTo = computed(() => found.value?.post.replyToPostId ?? null)

const publishedId = computed(() => (found.value?.post.status === 'published' ? found.value.post.id : null))

// The author a signed-in reader may block from the menu (E11-06, ADR-0091): never the reader themselves.
const blockable = computed(() =>
  found.value && props.signedIn && !found.value.own
    ? {
        accountId: found.value.post.authorAccountId,
        name: found.value.author ? blogTitle(found.value.author) : t('common.author'),
      }
    : null,
)

// The published post a signed-in reader may hide from their feeds (E11-07, ADR-0119): never their own.
const hideable = computed(() =>
  props.signedIn && found.value && !found.value.own ? publishedId.value : null,
)

// The author's published post in their personal blog is pinned at its top from the menu (E04-07, ADR-0126).
const pinState = computed<PostPinState>(() =>
  found.value?.own && publishedId.value && found.value.blog.type === 'personal'
    ? found.value.post.pinnedAt
      ? 'pinned'
      : 'unpinned'
    : null,
)

// The owner and the moderators of the topic pin its published post at its top and remove it (E11-09, ADR-0186).
const topicPinState = computed<PostPinState>(() =>
  props.topicStaff && publishedId.value && found.value?.blog.type === 'topic'
    ? found.value.post.pinnedAt
      ? 'pinned'
      : 'unpinned'
    : null,
)

// The author takes their published post off from the menu (E07-08, ADR-0155); a repost is only deleted.
const unpublishable = computed(() => Boolean(found.value?.own && publishedId.value && !repostOf.value))
const takenOff = computed(() => (found.value ? isUnpublished(found.value.post) : false))

// The history of versions (E07-09, ADR-0156): the author's, for a post published once; not a repost.
const historyOpen = ref(false)
const withHistory = computed(() => Boolean(found.value?.own && hasHistory(found.value.post)))
// The author edits their post (E07-16, ADR-0157): a published one without autosave, a draft as a draft.
// The co-author edits it too while it is published (E07-13, ADR-0232).
const editable = computed(() =>
  Boolean((found.value?.own && !repostOf.value) || (found.value?.coAuthored && publishedId.value)),
)
// «Соавтор»: the author of a published post invites and removes (also ends it on a post taken off); the co-author leaves.
const coAuthorOpen = ref(false)
const withCoAuthor = computed(() => {
  const post = found.value?.post
  if (!post || post.repostOfPostId) return false
  if (!found.value?.own) return Boolean(found.value?.coAuthored)
  return Boolean(publishedId.value || post.coAuthorAccountId || post.coAuthorInvitation)
})
// The answered invitation goes from the page with its buttons: the focus moves to the post.
const article = ref<HTMLElement | null>(null)
async function onInvitationAnswered(post: Post) {
  emit('co-author', post)
  await nextTick()
  article.value?.focus({ preventScroll: true })
}
// The statistics of a published post (E16-19, ADR-0251): the author's and the co-author's, on a page of their own.
const withStats = computed(() =>
  Boolean(publishedId.value && !repostOf.value && (found.value?.own || found.value?.coAuthored)),
)
// «Анонсировать в Telegram» (E19-19, FR-TG-8, ADR-0257): the author's published post written here, once one of their
// channels has announcements on. The browser asks after the page is shown; nothing is offered while it does not know.
const announceCandidate = computed(() =>
  Boolean(
    publishedId.value &&
    found.value?.own &&
    !repostOf.value &&
    found.value.post.origin !== 'telegram' &&
    !props.preview,
  ),
)
const announcement = ref<TelegramAnnouncement | null>(null)
const announceOpen = ref(false)
const withAnnounce = computed(
  () =>
    announceCandidate.value &&
    Boolean(announcement.value?.announceable) &&
    announcement.value!.channels.length > 0,
)
async function readAnnouncement() {
  announcement.value = null
  const id = publishedId.value
  if (!announceCandidate.value || !id) return
  const result = await (props.announcementApi ?? telegramAnnouncementApi()).load(id)
  if (publishedId.value === id && result.status === 200 && result.body)
    announcement.value = result.body as TelegramAnnouncement
}
onMounted(readAnnouncement)
watch([announceCandidate, publishedId], readAnnouncement)

function onMenuAction(action: string) {
  if (action === 'history') historyOpen.value = true
  else if (action === 'announce') announceOpen.value = true
  else if (action === 'stats' && publishedId.value) emit('edit', statsPath(publishedId.value))
  else if (action === 'co-author') coAuthorOpen.value = true
  else if (action === 'reply' && publishedId.value) emit('edit', replyEditorPath(publishedId.value))
  else if (action === 'edit' && found.value)
    emit(
      'edit',
      found.value.post.status === 'published'
        ? postEditorPath(found.value.post.id)
        : draftEditorPath(found.value.post.id),
    )
}
// «изменено» by the date of a published post edited after its first publication.
const editedAt = computed(() =>
  found.value?.post.status === 'published' && found.value.post.editedAt ? found.value.post.editedAt : null,
)

// The blog is named apart from the author only when it is not the author's own: a topic.
const inBlog = computed(() =>
  found.value && found.value.author?.id !== found.value.blog.id ? found.value.blog : null,
)

// The reading time (E07-15, ADR-0154): the server counts it; a post under a minute shows none.
const readingMinutes = computed(() => found.value?.post.readingMinutes ?? 0)

// The table of contents (ADR-0154): the headings of a post with enough of them; not in a repost or the preview.
const toc = computed(() => {
  const entries = found.value && !repostOf.value && !props.preview ? tocEntries(found.value.post.body) : []
  return hasToc(entries) ? entries : []
})
const active = ref<string | null>(null)
const tocOpen = ref(false)
// From 1240 px the table stands in the shell's right column, and the action panel has no «Оглавление».
const asideShown = useMediaQuery(asideQuery)
const tocSlot = inject(postTocKey, null)
let observer: IntersectionObserver | null = null

// The current section: the last heading above the reading line, read again whenever a heading crosses it.
function updateActive() {
  active.value = activeHeading(
    toc.value.map(({ id }) => ({
      id,
      top: document.getElementById(id)?.getBoundingClientRect().top ?? Number.POSITIVE_INFINITY,
    })),
    window.innerHeight * READING_LINE,
  )
}

function observe() {
  observer?.disconnect()
  observer = null
  active.value = null
  if (toc.value.length === 0 || typeof IntersectionObserver === 'undefined') return
  observer = new IntersectionObserver(updateActive, {
    rootMargin: `0px 0px -${Math.round((1 - READING_LINE) * 100)}% 0px`,
  })
  for (const { id } of toc.value) {
    const heading = document.getElementById(id)
    if (heading) observer.observe(heading)
  }
  updateActive()
}

function share() {
  if (tocSlot) tocSlot.value = toc.value.length > 0 ? { entries: toc.value, active: active.value } : null
}

onMounted(() => {
  observe()
  share()
})
watch(toc, observe, { flush: 'post' })
watch([toc, active], share)
onBeforeUnmount(() => {
  observer?.disconnect()
  if (tocSlot) tocSlot.value = null
})

// A heading chosen in the sheet: the sheet closes and gives the focus back first, then the page scrolls to it.
async function goFromSheet(id: string) {
  tocOpen.value = false
  await nextTick()
  goToHeading(id)
}
</script>

<script lang="ts">
// The text and what follows it come alive after the post's header and actions, each in a task of its own (#689,
// ADR-0264): the hydration of a long post no longer blocks the main thread in one piece.
const PostBlocks = deferHydration(PostBlocksPart)
const PostComments = deferHydration(PostCommentsPart)
const PostRepostsSection = deferHydration(PostRepostsSectionPart)
const PostReplies = deferHydration(PostRepliesPart)
const PostSummary = deferHydration(PostSummaryPart)
const PostAudio = deferHydration(PostAudioPart)
const PostRecommendations = deferHydration(PostRecommendationsPart)
</script>

<template>
  <section v-if="state.status === 'loading'" class="post" aria-busy="true" data-testid="post-loading">
    <span class="visually-hidden" role="status">{{ t('post.loading') }}</span>
    <div class="post__skeleton post__skeleton--short" />
    <div class="post__skeleton post__skeleton--title" />
    <div v-for="n in 3" :key="n" class="post__skeleton post__skeleton--line" />
  </section>

  <section v-else-if="state.status === 'not-found'" class="post post__message" data-testid="post-not-found">
    <h1 class="post__title">{{ t('post.notFound') }}</h1>
    <p class="post__muted">{{ t('post.notFoundText') }}</p>
    <NuxtLink to="/">{{ t('common.home') }}</NuxtLink>
  </section>

  <section v-else-if="state.status === 'sign-in'" class="post post__message" data-testid="post-sign-in">
    <h1 class="post__title">{{ t('post.signInRequired') }}</h1>
    <p class="post__muted">{{ t('post.signInRequiredText') }}</p>
    <a :href="signInPath ?? '/auth/sign-in'" data-testid="post-sign-in-link">{{ t('post.signInToRead') }}</a>
  </section>

  <section v-else-if="state.status === 'gone'" class="post post__message" data-testid="post-gone">
    <h1 class="post__title">{{ t('post.gone') }}</h1>
    <p class="post__muted">{{ t('post.goneText') }}</p>
    <NuxtLink to="/">{{ t('common.home') }}</NuxtLink>
  </section>

  <section v-else-if="state.status === 'blocked'" class="post post__message" data-testid="post-blocked">
    <h1 class="post__title">{{ t('post.blocked') }}</h1>
    <p class="post__muted">
      {{ state.authority ? t('post.blockedBy', { authority: state.authority }) : t('post.blockedText') }}
    </p>
    <NuxtLink to="/">{{ t('common.home') }}</NuxtLink>
  </section>

  <section v-else-if="state.status === 'error'" class="post post__message" data-testid="post-error">
    <h1 class="post__title">{{ t('post.loadFailed') }}</h1>
    <p class="post__muted" role="alert">{{ t('post.loadFailedText') }}</p>
    <UiButton variant="secondary" @click="$emit('retry')">{{ t('common.retry') }}</UiButton>
  </section>

  <article v-else-if="found" ref="article" class="post" tabindex="-1" data-testid="post">
    <CoAuthorInvitation
      v-if="found.post.coAuthorInvitation?.forReader && !preview"
      :post="found.post"
      :author="found.author ? blogTitle(found.author) : t('common.author')"
      @changed="onInvitationAnswered"
    />
    <!-- The moderation warning (E15-06, ADR-0198): a moderator's explanation above the post. -->
    <ModerationWarning v-if="found.post.moderationWarning" :text="found.post.moderationWarning" />
    <header class="post__header" data-testid="post-header">
      <NuxtLink
        v-if="found.author"
        :to="blogPath(found.author)"
        class="post__author"
        data-testid="post-author"
      >
        <UiAvatar
          :name="blogTitle(found.author)"
          :src="found.author.avatarUrl ?? undefined"
          :sources="found.author.avatarSources"
          size="md"
          decorative
        />
        <span class="post__author-name">{{ blogTitle(found.author) }}</span>
        <VerifiedMark v-if="found.author.verified" />
      </NuxtLink>
      <!-- The co-author once they accepted the invitation (E07-13, ADR-0232). -->
      <span v-if="found.post.coAuthor" class="post__co-author">
        <span class="post__muted">{{ t('coAuthor.and') }}</span>
        <NuxtLink :to="subsitePath(found.post.coAuthor)" class="post__author" data-testid="post-co-author">
          <UiAvatar
            :name="personName(found.post.coAuthor)"
            :sources="found.post.coAuthor.avatarSources"
            size="md"
            decorative
          />
          <span class="post__author-name">{{ personName(found.post.coAuthor) }}</span>
        </NuxtLink>
      </span>
      <p class="post__muted post__meta">
        <template v-if="inBlog">
          <NuxtLink :to="subsitePath(inBlog)" class="post__blog" data-testid="post-blog">{{
            blogTitle(inBlog)
          }}</NuxtLink>
          <span aria-hidden="true"> · </span>
        </template>
        <span v-if="found.post.status === 'draft'" data-testid="post-draft">{{
          takenOff ? t('post.unpublished') : t('post.draft')
        }}</span>
        <time v-else-if="found.post.publishedAt" :datetime="found.post.publishedAt" data-testid="post-date">{{
          dateFormat.format(new Date(found.post.publishedAt))
        }}</time>
        <!-- A material of the platform (E07-14, ADR-0194): the editorial staff marked it. -->
        <template v-if="found.post.editorial">
          <span aria-hidden="true"> · </span>
          <span data-testid="post-editorial">{{ t('post.editorial') }}</span>
        </template>
        <!-- Held by the antispam (E15-23a, ADR-0183): the API marks it for its author alone. -->
        <template v-if="found.post.underReview">
          <span aria-hidden="true"> · </span>
          <span
            :title="found.post.premoderated ? t('post.premoderatedHint') : t('post.underReviewHint')"
            data-testid="post-under-review"
            >{{ t('post.underReview') }}</span
          >
        </template>
        <template v-if="editedAt">
          <span aria-hidden="true"> · </span>
          <time
            :datetime="editedAt"
            :title="t('post.editedAt', { date: dateFormat.format(new Date(editedAt)) })"
            data-testid="post-edited"
            ><span class="visually-hidden">{{
              t('post.editedAt', { date: dateFormat.format(new Date(editedAt)) })
            }}</span
            ><span aria-hidden="true">{{ t('post.edited') }}</span></time
          >
        </template>
        <template v-if="readingMinutes > 0">
          <span aria-hidden="true"> · </span>
          <span :title="t('post.readingTime')" data-testid="post-reading-time"
            ><span class="visually-hidden">{{ t('post.readingTime') }}: </span
            >{{ t('post.readingMinutes', { count: readingMinutes }) }}</span
          >
        </template>
        <!-- Carried over from Telegram (E19-12, FR-TG-5, ADR-0244): the mark, and the original unless the author hid it. -->
        <template v-if="found.post.origin === 'telegram'">
          <span aria-hidden="true"> · </span>
          <TelegramMark :url="found.post.source?.url" />
        </template>
      </p>
      <SubscribeButton
        v-if="subscriptions && publishedId && !preview && !(found.own && found.blog.type === 'personal')"
        :blog="found.blog"
        :subscriptions="subscriptions"
        data-testid="post-subscribe"
      />
      <PostMenu
        v-if="!preview"
        :own="found.own"
        :path="found.path"
        :features="features"
        :remove="remove"
        :author="blockable"
        :hide-post-id="hideable"
        :thread-post-id="signedIn ? publishedId : null"
        :pin-state="pinState"
        :pin="pin"
        :unpublish="unpublishable ? unpublish : undefined"
        :history="withHistory"
        :edit="editable"
        :co-author="withCoAuthor"
        :stats="withStats"
        :announce="withAnnounce"
        :reply="Boolean(publishedId && !repostOf)"
        :topic-pin-state="topicPinState"
        :topic-pin="topicPin"
        :topic-remove="topicRemove"
        :load-reasons="loadReasons"
        @action="onMenuAction"
      />
      <PostVersions
        v-if="withHistory"
        v-model:open="historyOpen"
        :post-id="found.post.id"
        :revision="found.post.revision"
        @restored="emit('updated', $event)"
      />
      <TelegramAnnounceDialog
        v-if="withAnnounce && publishedId"
        v-model:open="announceOpen"
        :post-id="publishedId"
        :announcement="announcement"
        :api="announcementApi"
        @changed="announcement = $event"
      />
      <CoAuthorDialog
        v-if="withCoAuthor && !preview"
        v-model:open="coAuthorOpen"
        :post="found.post"
        :own="found.own"
        @changed="emit('co-author', $event)"
      />
    </header>
    <!-- The first posts of a new account (E15-09, ADR-0188): the API marks it for its author alone. -->
    <p
      v-if="found.post.premoderated"
      class="post__muted post__premoderation"
      role="note"
      data-testid="post-premoderation"
    >
      {{ t('post.premoderatedNote') }}
    </p>
    <div v-if="replyTo" class="post__reply-to" data-testid="post-reply-to">
      <p class="post__muted post__reply-label">{{ t('replies.replyTo') }}</p>
      <EmbeddedPostCard :card="found.post.embeddedPosts?.[replyTo] ?? null" />
    </div>
    <h1 v-if="found.post.title" class="post__title" data-testid="post-title" dir="auto">
      {{ isolateRtlText(found.post.title) }}
    </h1>
    <!-- The automatic summary of a long post (E17-11, ADR-0271), read in the browser. -->
    <PostSummary
      v-if="publishedId && !repostOf && !preview"
      :key="`summary:${publishedId}`"
      :post-id="publishedId"
    />
    <!-- The reading of a long post aloud (E17-12, ADR-0272), read in the browser. -->
    <PostAudio
      v-if="publishedId && !repostOf && !preview"
      :key="`audio:${publishedId}`"
      :post-id="publishedId"
      :title="found.post.title"
    />
    <template v-if="repostOf">
      <p v-if="found.post.repostText" class="post__repost-text" dir="auto" data-testid="post-repost-text">
        {{ found.post.repostText }}
      </p>
      <NuxtLink :to="`/u/-/${repostOf}`" class="post__repost-link" data-testid="post-repost-original">{{
        t('reposts.original')
      }}</NuxtLink>
    </template>
    <PostBlocks
      v-else
      :document="found.post.body"
      :images="found.post.images"
      :previews="found.post.imagePreviews"
      :loops="found.post.imageLoops"
      :mentions="found.post.mentions"
      :embedded-posts="found.post.embeddedPosts"
    />
    <!-- The end of the text: once it is on screen, the reader read the post through (E16-19, ADR-0251). -->
    <div class="post__end" data-post-end aria-hidden="true" />
    <!-- Drawn last (it sticks to the bottom of the window), but before the comments for Tab and a screen reader: a post
      with a thousand comments would put its «Нравится» behind all of them. -->
    <PostActions
      v-if="!preview"
      class="post__actions"
      :path="found.path"
      :title="found.post.title"
      :post-id="publishedId"
      :own="found.own"
      :likes="likes"
      :bookmarks="bookmarks"
      :contents="toc.length > 0 && !asideShown"
      @contents="tocOpen = true"
    />
    <div v-if="!preview" id="comments" class="post__comments">
      <PostComments
        v-if="found.post.status === 'published'"
        :key="found.post.id"
        :post-id="found.post.id"
        :post-path="found.path"
        :likes="likes"
      />
    </div>
    <PostRepostsSection
      v-if="publishedId && !repostOf && !preview"
      :key="`reposts:${publishedId}`"
      class="post__reposts"
      :post-id="publishedId"
      :can-repost="Boolean(signedIn) && !found.own && !found.coAuthored"
    />
    <PostReplies
      v-if="publishedId && !repostOf && !preview"
      :key="`replies:${publishedId}`"
      class="post__replies"
      :post-id="publishedId"
    />
    <PostRecommendations
      v-if="publishedId && !repostOf && !preview"
      :key="`recommendations:${publishedId}`"
      class="post__recommendations"
      :post-id="publishedId"
    />
    <UiSheet v-if="toc.length > 0" v-model:open="tocOpen" :title="t('post.toc')">
      <PostToc :entries="toc" :active="active" @go="goFromSheet" />
    </UiSheet>
  </article>
</template>

<style scoped>
.post {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
  padding: var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.post__actions {
  order: 1;
}

.post__message {
  align-items: flex-start;
}

.post__title {
  margin: 0;
  font-family: var(--font-family-reading);
  font-size: var(--font-size-3xl);
  font-weight: var(--font-weight-bold);
  overflow-wrap: anywhere;
}

.post__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post__header {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2) var(--space-3);
  min-width: 0;
}

.post__author {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
}

.post__co-author {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
}

.post:focus {
  outline: none;
}

.post__author:hover .post__author-name {
  text-decoration: underline;
}

.post__author-name {
  overflow-wrap: anywhere;
}

.post__meta {
  overflow-wrap: anywhere;
}

/* The comments under the post (E09-02); «Комментарии» of the action panel leads to them. */
.post__repost-text {
  margin: 0;
  white-space: pre-line;
  overflow-wrap: anywhere;
}

.post__repost-link {
  align-self: flex-start;
  color: var(--color-accent);
  font-weight: var(--font-weight-medium);
}

.post__premoderation {
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  overflow-wrap: anywhere;
}

.post__reply-to {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin-bottom: var(--space-3);
}

.post__reply-label {
  margin: 0;
  font-size: var(--font-size-sm);
}

.post__recommendations,
.post__replies,
.post__reposts {
  margin-top: var(--space-6);
}

.post__comments {
  margin-top: var(--space-6);
  scroll-margin-top: calc(var(--space-16) + var(--space-4));
}

.post__blog {
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
}

.post__blog:hover {
  text-decoration: underline;
}

.post__skeleton {
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.post__skeleton--short {
  width: 30%;
  height: var(--space-4);
}

.post__skeleton--title {
  width: 70%;
  height: var(--space-8);
}

.post__skeleton--line {
  height: var(--space-4);
}

/* On a phone the date wraps beside the name, so the menu keeps the end of the line instead of a line of its own. */
@media (max-width: 639px) {
  .post__meta {
    flex: 1 1 calc(var(--space-16) * 2);
    min-width: 0;
  }
}
</style>
