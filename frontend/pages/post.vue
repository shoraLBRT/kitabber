<script setup lang="ts">
// The post page (E07-02, FR-POST, ADR-0041) at `<blog address>/<id>-<slug>`: `/u/<blog>/<id>-<slug>` in a personal
// blog and `/<topic>/<id>-<slug>` in a topic, one page for both. The last segment must begin with a post id, so the
// page never takes the address of another page (`/u/<blog>/comments`, `/settings/blog`). The id alone finds the post;
// any other slug or blog in the address leads, with 301 on the server, to the canonical address. The first render
// happens on the server with the reader's access token, so the author sees their draft; later lookups in the browser
// go through server/routes/bff/post.get.ts.
import PostView from '~/components/post/PostView.vue'
import { lookUpPost, subsitePath, type Post, type PostLookup } from '~/api/posts'
import type { SanctionReason } from '~/api/topic-moderation'
import type { ManagementLookup } from '~/api/topic-management'
import { useSubscriptionMarks } from '~/composables/useBlogSubscriptions'
import { bookmarksKey } from '~/composables/useBookmarks'
import { t } from '../i18n'
import { isPostClosed } from '../utils/indexing'
import { postMarkup, postMeta, postTitle } from '../utils/seo'

definePageMeta({
  path: '/u/:blog/:post([0-9a-fA-F]{8}-[^/]*)',
  alias: ['/:blog/:post([0-9a-fA-F]{8}-[^/]*)'],
  // The action panel takes the place of the phone's floating «Написать» (E07-04).
  writeButton: false,
})

const route = useRoute()
const { $api } = useNuxtApp()
const segment = computed(() => String(route.params.post))

const { data, pending, refresh } = await useAsyncData(
  () => `post:${segment.value}`,
  (): Promise<PostLookup> =>
    import.meta.server
      ? lookUpPost($api, segment.value, useRequestEvent()?.context.auth?.accountId ?? null)
      : $fetch<PostLookup>('/bff/post', { query: { post: segment.value } }).catch(() => ({
          status: 'error' as const,
        })),
  { lazy: true },
)

const state = computed(() => (pending.value || !data.value ? { status: 'loading' as const } : data.value))

// One address per post: a wrong or old slug, a blog id instead of its nickname or another blog lead to its own one.
const canonical = (found: PostLookup | null | undefined) =>
  found?.status === 'found' && found.path !== route.path
    ? navigateTo(
        { path: found.path, query: route.query, hash: route.hash },
        { redirectCode: 301, replace: true },
      )
    : undefined

if (import.meta.server) {
  // 404 for a missing post, 410 for one taken off (ADR-0155), 451 for one blocked on a request of an authority
  // (ADR-0191), 500 when the API failed (E02-07, ADR-0057).
  const code = responseStatus(data.value)
  if (code) setResponseStatus(useRequestEvent()!, code)
  await canonical(data.value)
}

watch(data, (found) => canonical(found))

// The «…» menu (E07-05, ADR-0053): its flagged items, and deleting the author's post through the site's server
// (server/routes/bff/post.delete.ts); a deleted post leaves for its blog with a toast.
// The likes of the published post and of its comments (E10-01, ADR-0061), read in the browser once it is shown.
const likes = useLikes(() =>
  state.value.status === 'found' && state.value.post.status === 'published' ? state.value.post.id : null,
)

// The bookmarks of the published post and of its comments (E10-07, ADR-0113), read in the browser for a signed-in
// person into the store app.vue provides; the comment menus take them from the same store.
const bookmarks = inject(bookmarksKey, null)
onMounted(() => {
  watch(
    () =>
      state.value.status === 'found' && state.value.post.status === 'published' ? state.value.post.id : null,
    (id) => {
      if (id !== null) void bookmarks?.loadPost(id)
    },
    { immediate: true },
  )
})

// «Подписаться» of the published post's topic or blog (E11-03a, ADR-0227), from the store the feed cards use.
const subscriptions = useSubscriptionMarks(() =>
  state.value.status === 'found' && state.value.post.status === 'published' ? [state.value.blog.id] : [],
)

// The view counter (E07-06, ADR-0071): the opening of a reader's published post with where the reader came from and,
// with consent, its reading time and its read-through (E16-19, ADR-0251): the mark after the text came on screen.
usePostViews(
  () =>
    state.value.status === 'found' && state.value.post.status === 'published' && !state.value.own
      ? state.value.post.id
      : null,
  () => document.querySelector<HTMLElement>('[data-post-end]'),
)

const features = useFeatureFlags()
const toast = useToast()
const account = useAccount()

async function remove(): Promise<boolean> {
  const found = data.value
  if (found?.status !== 'found') return false
  try {
    await $fetch('/bff/post', { method: 'DELETE', query: { id: found.post.id } })
  } catch {
    return false
  }
  toast.show(t('post.deleted'), { tone: 'success' })
  await navigateTo(subsitePath(found.blog), { replace: true })
  return true
}

// «Закрепить в блоге» (E04-07, ADR-0126): the site's server pins the author's post (server/routes/bff/post-pin.put.ts)
// and the page takes the post it answers with, so the menu offers «Открепить» next.
async function pin(pinned: boolean): Promise<boolean> {
  const found = data.value
  if (found?.status !== 'found') return false
  try {
    const post = await $fetch<Post>('/bff/post-pin', { method: 'PUT', body: { id: found.post.id, pinned } })
    data.value = { ...found, post }
  } catch {
    return false
  }
  // The blog's first page is read again with the pinned post first.
  clearNuxtData((key) => key.startsWith('feed:blog:'))
  return true
}

// The tools of the topic's owner and moderators (E11-09, ADR-0186): in the browser, the page reads the reader's role in
// the topic of a published post (server/routes/bff/topic-management.get.ts) and offers «Закрепить в теме» and «Убрать
// из темы»; the site's server does them (server/routes/bff/topic-moderation.post.ts). The server checks the role again.
const topicStaff = ref(false)
onMounted(() => {
  watch(
    () =>
      account.value.signedIn && state.value.status === 'found' && state.value.blog.type === 'topic'
        ? state.value.blog.id
        : null,
    async (topicId) => {
      topicStaff.value = false
      if (topicId === null) return
      const found = await $fetch<ManagementLookup>('/bff/topic-management', { query: { id: topicId } }).catch(
        () => null,
      )
      topicStaff.value =
        found?.status === 'found' &&
        (found.management.role === 'owner' || found.management.role === 'moderator')
    },
    { immediate: true },
  )
})

async function moderateTopic(body: Record<string, unknown>): Promise<boolean> {
  const found = data.value
  if (found?.status !== 'found') return false
  try {
    await $fetch('/bff/topic-moderation', { method: 'POST', body: { ...body, id: found.post.id } })
  } catch {
    return false
  }
  await refresh()
  clearNuxtData((key) => key.startsWith('feed:'))
  return true
}

const topicPin = (pinned: boolean) => moderateTopic({ action: pinned ? 'pin' : 'unpin' })
const topicRemove = (reason: string, note: string | null) => moderateTopic({ action: 'remove', reason, note })
const loadReasons = () => $fetch<SanctionReason[]>('/bff/moderation-reasons').catch(() => null)

// «Снять с публикации» (E07-08, ADR-0155): the site's server takes the author's post off
// (server/routes/bff/post-unpublish.post.ts); the page stays at its address and shows the draft it answers with. The
// feeds' pages in the browser are read again without it.
async function unpublish(): Promise<boolean> {
  const found = data.value
  if (found?.status !== 'found') return false
  try {
    const post = await $fetch<Post>('/bff/post-unpublish', { method: 'POST', body: { id: found.post.id } })
    data.value = { ...found, post }
  } catch {
    return false
  }
  clearNuxtData((key) => key.startsWith('feed:'))
  return true
}

// A version brought back from «История версий» (E07-09, ADR-0156): the page shows the post the server answered with,
// and the feeds' pages in the browser are read again with the new text.
function onUpdated(post: Post) {
  const found = data.value
  if (found?.status !== 'found') return
  data.value = { ...found, post }
  clearNuxtData((key) => key.startsWith('feed:'))
}

// The co-author invited, accepted or gone (E07-13, ADR-0232): the page shows the post as it now is. Only the reader who
// accepts becomes its co-author here; the one who leaves stops being one. The feeds are read again: the post is in the
// co-author's blog too.
function onCoAuthor(post: Post) {
  const found = data.value
  if (found?.status !== 'found') return
  const accepted = found.post.coAuthorInvitation?.forReader === true
  data.value = {
    ...found,
    post,
    coAuthored: Boolean(post.coAuthorAccountId) && (found.coAuthored || accepted),
  }
  clearNuxtData((key) => key.startsWith('feed:'))
}

// What search engines and link previews read (E05-24, ADR-0150; E17-01, ADR-0207), rendered on the server where they
// look: the title, the description, the Open Graph tags and the schema.org markup of a published post (utils/seo.ts). A
// post that is a draft, gone, blocked or kept from guests has only the title of its state and asks not to be indexed. One
// its author or its blog closed to search engines (ADR-0228) asks so too, but a link to it keeps its card.
const shared = computed(() =>
  state.value.status === 'found' && state.value.post.status === 'published' ? state.value : null,
)
const origin = useSiteOrigin()
const meta = computed(() => (shared.value ? postMeta(shared.value, origin) : null))

const stateTitles: Partial<Record<PostLookup['status'] | 'loading', string>> = {
  'not-found': t('post.notFound'),
  'sign-in': t('post.signInRequired'),
  gone: t('post.gone'),
  blocked: t('post.blocked'),
}
useHead(() => ({
  title:
    state.value.status === 'found'
      ? postTitle(state.value.post)
      : (stateTitles[state.value.status] ?? t('post.post')),
}))

useSeoMeta({
  robots: () =>
    state.value.status === 'loading' || (shared.value && !isPostClosed(shared.value.post, shared.value.blog))
      ? undefined
      : 'noindex',
  description: () => meta.value?.description,
  ogType: () => meta.value?.ogType,
  ogTitle: () => meta.value?.ogTitle,
  ogDescription: () => meta.value?.ogDescription,
  ogUrl: () => meta.value?.ogUrl,
  ogImage: () => meta.value?.ogImage,
  ogImageWidth: () => meta.value?.ogImageWidth,
  ogImageHeight: () => meta.value?.ogImageHeight,
  articlePublishedTime: () => meta.value?.articlePublishedTime,
  articleModifiedTime: () => meta.value?.articleModifiedTime,
  articleAuthor: () => meta.value?.articleAuthor,
  twitterCard: () => meta.value?.twitterCard,
})

// A data script: the CSP plugin gives it the page's nonce (ADR-0141), and postJsonLd escapes `<`, so no text ends it.
useHead(() =>
  shared.value
    ? {
        script: [
          {
            key: 'post-json-ld',
            type: 'application/ld+json',
            innerHTML: postMarkup(shared.value, origin),
          },
        ],
      }
    : {},
)
</script>

<template>
  <PostView
    :state="state"
    :sign-in-path="`/auth/sign-in?returnTo=${encodeURIComponent(route.fullPath)}`"
    :features="features"
    :remove="remove"
    :pin="pin"
    :unpublish="unpublish"
    :topic-staff="topicStaff"
    :topic-pin="topicPin"
    :topic-remove="topicRemove"
    :load-reasons="loadReasons"
    :likes="likes"
    :bookmarks="bookmarks"
    :subscriptions="subscriptions"
    :signed-in="account.signedIn"
    @retry="refresh()"
    @updated="onUpdated"
    @co-author="onCoAuthor"
    @edit="navigateTo($event)"
  />
</template>
