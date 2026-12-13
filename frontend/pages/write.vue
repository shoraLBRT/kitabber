<script setup lang="ts">
// New post (E05-01, E05-09, docs/ui/editor.md): the editor window over the shell with the title, the topic and
// «Опубликовать» (components/editor/PostEditor.vue). The topics and publishing go through the site's server
// (composables/usePostPublishing.ts, ADR-0018). A published post opens on its page; a guest who publishes gets the
// sign-in window (ADR-0032). Opened by «Развернуть» of the quick post (E05-29, ADR-0055), the editor starts from its
// text, photos and topic. Closing goes back. The post is a draft with autosave (E05-22, ADR-0131): once the server
// keeps it, the address becomes /write?draft=<id>, so a closed tab opened again (or a reload) finds the text; a text
// not yet on the server (a guest's, one written without the network) comes back from the browser.
// /write?post=<id> edits the author's published post (E07-16, ADR-0157): no autosave, «Сохранить» saves the edit and
// opens the post; leaving with unsaved edits asks first. Someone else's post, a draft or a missing one is not edited.
// The chosen topic's rules (E11-10, ADR-0197) are read in the browser through /bff/topic-management.
import PostEditor from '~/components/editor/PostEditor.vue'
import { loadDraft, type DraftLookup } from '~/api/drafts'
import { loadPostForEdit, type PostEditLookup } from '~/api/post-edit'
import { commentDefaultApi, ownCommentDefault } from '~/api/comment-default'
import { loadTopicRules } from '~/api/topic-management'
import type { CommentPolicy } from '~/api/posts'
import { trackFunnelStep } from '~/composables/useFunnels'
import { t } from '../i18n'

const router = useRouter()
const route = useRoute()
// «Написать в тему» on a topic page (E11-01) opens /write?topic=<id> with that topic chosen.
const topicId = typeof route.query.topic === 'string' ? route.query.topic : null
const draftKey = typeof route.query.draft === 'string' && route.query.draft !== '' ? route.query.draft : null
const postKey = typeof route.query.post === 'string' && route.query.post !== '' ? route.query.post : null
// «Ответить постом» (E07-10, ADR-0163) opens /write?reply=<id>: a new post in reply to that one.
const replyKey = typeof route.query.reply === 'string' && route.query.reply !== '' ? route.query.reply : null
useHead({ title: postKey ? t('pages.editPost') : t('pages.write') })
const authWindow = useAuthWindow()
const { account, publish, saveDraft, saveEdit, uploadImage, video, attachment, openPublished } =
  usePostPublishing()
const { data: topics } = await useTopics()
const { $api } = useNuxtApp()
const { data: lookup } = await useAsyncData(`draft:${draftKey}`, (): Promise<DraftLookup> =>
  !draftKey || postKey || !account.value.signedIn
    ? Promise.resolve({ status: 'missing' })
    : import.meta.server
      ? loadDraft($api, draftKey)
      : $fetch<DraftLookup>('/bff/draft', { query: { id: draftKey } }).catch((): DraftLookup => ({
          status: 'error',
        })),
)
const draft = computed(() => (lookup.value?.status === 'found' ? lookup.value.draft : null))
const { data: editLookup } = await useAsyncData(`post-edit:${postKey}`, (): Promise<PostEditLookup> =>
  !postKey || !account.value.signedIn
    ? Promise.resolve({ status: 'missing' })
    : import.meta.server
      ? loadPostForEdit($api, postKey, useRequestEvent()?.context.auth?.accountId ?? null)
      : $fetch<PostEditLookup>('/bff/post-edit', { query: { id: postKey } }).catch((): PostEditLookup => ({
          status: 'error',
        })),
)
const edited = computed(() => (editLookup.value?.status === 'found' ? editLookup.value.post : null))
// A new post starts with «Кто может комментировать по умолчанию» of the author's blog (E09-14, ADR-0166); a draft and a
// published post keep their own. Without it the editor starts with «все».
const { data: defaultComments } = await useAsyncData('comment-default', (): Promise<CommentPolicy | null> =>
  draftKey || postKey || !account.value.signedIn
    ? Promise.resolve(null)
    : import.meta.server
      ? ownCommentDefault($api)
      : commentDefaultApi().load(),
)

// The quick post's hand-off is taken once: coming back to /write later starts empty.
const { handoff } = useQuickPost()
const initial = postKey ? null : handoff.value
handoff.value = null

const editor = ref<InstanceType<typeof PostEditor>>()

// The first step of the publishing funnel (E17-09, ADR-0268): the editor of a new post opened, with consent only.
onMounted(() => {
  if (!postKey) trackFunnelStep('publishing', 'editor-opened')
})

function close() {
  if (window.history.state?.back) router.back()
  else void navigateTo('/')
}

function onUnauthorized() {
  authWindow.value = { open: true, mode: 'sign-in' }
}

// The draft the text is saved in now goes into the address, without a new step in the history.
function onDraft(id: string) {
  void router.replace({ query: { ...route.query, draft: id } })
}

// The saved edit opens on the post's page, read again with the new text.
function onSaved(path: string) {
  clearNuxtData((key) => key.startsWith('post:'))
  openPublished(path, true)
}

// Leaving the edit of a published post with unsaved changes asks first; the edit stays in the browser anyway.
onBeforeRouteLeave(() => !editor.value?.unsaved || window.confirm(t('editor.editLeave')))
</script>

<template>
  <section v-if="postKey && !edited" class="write-missing" data-testid="edit-missing">
    <p>{{ editLookup?.status === 'error' ? t('editor.editLoadFailed') : t('editor.editMissing') }}</p>
    <NuxtLink to="/">{{ t('common.home') }}</NuxtLink>
  </section>
  <PostEditor
    v-else
    ref="editor"
    :topics="topics"
    :publish="publish"
    :save-draft="postKey ? undefined : saveDraft"
    :draft="draft"
    :draft-key="draftKey"
    :edit="edited"
    :save-edit="saveEdit"
    :upload-image="uploadImage"
    :video="video"
    :attachment="attachment"
    :initial="initial"
    :topic-id="topicId"
    :default-comments="defaultComments"
    :reply-to-id="postKey || draftKey ? null : replyKey"
    :load-topic-rules="loadTopicRules"
    @close="close"
    @draft="onDraft"
    @published="openPublished($event, true)"
    @saved="onSaved"
    @unauthorized="onUnauthorized"
  />
</template>

<style scoped>
.write-missing {
  padding: var(--space-6) var(--space-4);
  color: var(--color-text);
}
</style>
