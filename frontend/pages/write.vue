<script setup lang="ts">
// New post (E05-01, E05-09, docs/ui/editor.md): the editor window over the shell with the title, the topic and
// «Опубликовать» (components/editor/PostEditor.vue). The topics and publishing go through the site's server
// (composables/usePostPublishing.ts, ADR-0018). A published post opens on its page; a guest who publishes gets the
// sign-in window (ADR-0032). Opened by «Развернуть» of the quick post (E05-29, ADR-0055), the editor starts from its
// text, photos and topic. Closing goes back. The post is a draft with autosave (E05-22, ADR-0131): once the server
// keeps it, the address becomes /write?draft=<id>, so a closed tab opened again (or a reload) finds the text; a text
// not yet on the server (a guest's, one written without the network) comes back from the browser.
import PostEditor from '~/components/editor/PostEditor.vue'
import { loadDraft, type DraftLookup } from '~/api/drafts'
import { t } from '../i18n'

useHead({ title: t('pages.write') })

const router = useRouter()
const route = useRoute()
// «Написать в тему» on a topic page (E11-01) opens /write?topic=<id> with that topic chosen.
const topicId = typeof route.query.topic === 'string' ? route.query.topic : null
const draftKey = typeof route.query.draft === 'string' && route.query.draft !== '' ? route.query.draft : null
const authWindow = useAuthWindow()
const { account, publish, saveDraft, uploadImage, video, openPublished } = usePostPublishing()
const { data: topics } = await useTopics()
const { $api } = useNuxtApp()
const { data: lookup } = await useAsyncData(`draft:${draftKey}`, (): Promise<DraftLookup> =>
  !draftKey || !account.value.signedIn
    ? Promise.resolve({ status: 'missing' })
    : import.meta.server
      ? loadDraft($api, draftKey)
      : $fetch<DraftLookup>('/bff/draft', { query: { id: draftKey } }).catch((): DraftLookup => ({
          status: 'error',
        })),
)
const draft = computed(() => (lookup.value?.status === 'found' ? lookup.value.draft : null))

// The quick post's hand-off is taken once: coming back to /write later starts empty.
const { handoff } = useQuickPost()
const initial = handoff.value
handoff.value = null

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
</script>

<template>
  <PostEditor
    :topics="topics"
    :publish="publish"
    :save-draft="saveDraft"
    :draft="draft"
    :draft-key="draftKey"
    :upload-image="uploadImage"
    :video="video"
    :initial="initial"
    :topic-id="topicId"
    @close="close"
    @draft="onDraft"
    @published="openPublished($event, true)"
    @unauthorized="onUnauthorized"
  />
</template>
