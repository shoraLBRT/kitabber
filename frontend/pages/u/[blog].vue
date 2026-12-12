<script setup lang="ts">
// A blog's page (E04-02, FR-PROFILE, docs/ui/blog.md) at /u/<nickname>, or /u/<id> while the blog has no nickname;
// the tabs are child pages (/u/<blog> and /u/<blog>/comments), so they switch without a reload and keep their
// addresses. The first render happens on the server with the reader's access token, so a guest gets the whole page
// and the owner sees it as the owner; later lookups in the browser go through server/routes/bff/blog-profile.get.ts.
// The owner changes the cover here (E04-04): the picture goes through /bff/media, the cover through /bff/own-cover.
import BlogView, { type BlogTab } from '~/components/blog/BlogView.vue'
import type { CoverActions } from '~/components/blog/BlogCover.vue'
import type { MediaUpload } from '~/api/media'
import {
  blogPath,
  blogTitle,
  lookUpProfile,
  type Profile,
  type ProfileLookup,
  type ProfileSave,
} from '~/api/profiles'
import { fetchBlogAchievements, type AchievementsState } from '~/api/achievements'
import { subsitePath } from '~/api/posts'
import { t } from '../../i18n'

const route = useRoute()
const { $api } = useNuxtApp()
const segment = computed(() => String(route.params.blog))

const { data, pending, refresh } = await useAsyncData(
  () => `blog:${segment.value}`,
  (): Promise<ProfileLookup> =>
    import.meta.server
      ? lookUpProfile($api, segment.value)
      : $fetch<ProfileLookup>('/bff/blog-profile', { query: { blog: segment.value } }).catch(() => ({
          status: 'error' as const,
        })),
  { lazy: true },
)

const state = computed(() => (pending.value || !data.value ? { status: 'loading' as const } : data.value))
const tab = computed<BlogTab>(() => (route.path.endsWith('/comments') ? 'comments' : 'posts'))
const owner = computed(() => state.value.status === 'found' && state.value.owner)
// The subscriber numbers and «Подписаться» (E11-03, ADR-0085).
const subscription = useSubscription(() => (state.value.status === 'found' ? state.value.profile : null))

if (import.meta.server) {
  const found = data.value
  // 404 for a missing blog, 500 when the API failed (E02-07, ADR-0057).
  const code = responseStatus(found)
  if (code) setResponseStatus(useRequestEvent()!, code)
  // One address per blog: an id, `@nick` or another case of the nickname leads to the blog's own address.
  // A topic lives at its own address (E11-01): /u/<topic> leads to /<topic>.
  if (found?.status === 'found' && found.profile.type === 'topic')
    await navigateTo(subsitePath(found.profile), { redirectCode: 301 })
  else if (found?.status === 'found') {
    const canonical = blogPath(found.profile)
    if (canonical !== `/u/${segment.value}`)
      await navigateTo(tab.value === 'comments' ? `${canonical}/comments` : canonical, { redirectCode: 301 })
  }
}

const failed = (): ProfileSave => ({ status: 'error' })
const coverActions: CoverActions = {
  upload(file) {
    const form = new FormData()
    form.append('file', file, file.name)
    return $fetch<MediaUpload>('/bff/media', { method: 'POST', body: form }).catch((): MediaUpload => ({
      status: 'error',
    }))
  },
  save: (input) => $fetch<ProfileSave>('/bff/own-cover', { method: 'PUT', body: input }).catch(failed),
  remove: () => $fetch<ProfileSave>('/bff/own-cover', { method: 'DELETE' }).catch(failed),
}

function onSaved(profile: Profile) {
  if (data.value?.status === 'found') data.value = { ...data.value, profile }
}

// «Заблокировать» / «Разблокировать» of the header (E11-06): the profile keeps what the black list holds now. The blog's
// posts leave the reader's view on the next read of the list, as in every feed (ADR-0091).
const account = useAccount()
// «онлайн» beside the name (E04-09, ADR-0231), over the realtime channel of a signed-in reader.
const online = usePresence(() =>
  account.value.signedIn && state.value.status === 'found' ? state.value.profile.accountId : null,
)
// The showcase of achievements (E16-14, ADR-0260): asked in the browser once the blog is known to be a person's and open
// to the reader, so the page itself does not wait for it.
const achievementsOf = computed(() =>
  state.value.status === 'found' &&
  state.value.profile.type === 'personal' &&
  !(state.value.profile.hidden && !account.value.signedIn)
    ? state.value.profile.id
    : null,
)
const achievementsData = useLazyAsyncData(
  () => `blog-achievements:${achievementsOf.value ?? ''}`,
  () => (achievementsOf.value ? fetchBlogAchievements(achievementsOf.value) : Promise.resolve(null)),
  { server: false, watch: [achievementsOf] },
)
const achievements = computed<AchievementsState | undefined>(() => {
  if (!achievementsOf.value) return undefined
  const loaded = achievementsData.data.value
  return achievementsData.pending.value || !loaded ? { status: 'loading' } : loaded
})

function onBlocked(blocked: boolean) {
  if (data.value?.status === 'found')
    data.value = { ...data.value, profile: { ...data.value.profile, blocked } }
}

function onUnauthorized() {
  window.location.assign(`/auth/sign-in?returnTo=${encodeURIComponent(route.fullPath)}`)
}

// A hidden profile (E04-10, ADR-0128) and a blog its owner closed to search engines (ADR-0228) ask them not to index
// it, whoever reads it.
const closed = computed(() => state.value.status === 'found' && isBlogClosed(state.value.profile))

useHead(() => ({
  meta: closed.value ? [{ name: 'robots', content: 'noindex' }] : [],
  title:
    state.value.status === 'found'
      ? blogTitle(state.value.profile)
      : state.value.status === 'not-found'
        ? t('blog.notFound')
        : t('blog.blog'),
}))
useBlogSeo(() => (state.value.status === 'found' ? state.value.profile : null))
</script>

<template>
  <BlogView
    :state="state"
    :base="`/u/${segment}`"
    :tab="tab"
    :cover-actions="coverActions"
    :subscription="{ state: subscription.state.value, busy: subscription.busy.value }"
    :signed-in="account.signedIn"
    :online="online"
    :achievements="achievements"
    @retry="refresh()"
    @retry-achievements="achievementsData.refresh()"
    @blocked="onBlocked"
    @saved="onSaved"
    @unauthorized="onUnauthorized"
    @subscribe="subscription.toggle()"
    @bell="subscription.toggleBell()"
  >
    <template #default="{ profile }">
      <NuxtPage :owner="owner" :blog-id="profile.id" :blocked="profile.blocked" />
    </template>
  </BlogView>
</template>
