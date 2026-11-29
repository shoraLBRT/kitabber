<script setup lang="ts">
// The preview of a post (E05-23, FR-EDITOR, ADR-0149) at /write/preview/<id>: the author's draft as the server keeps it,
// drawn by the post page's own PostView and PostBlocks — the same header, title and blocks, with the pictures, the
// mentions, the link cards and the polls the server resolved on saving. The editor saves the text first and frames
// this page at the width of a computer or of a phone (components/editor/PostPreview.vue); only this page may be framed,
// and only by the site itself (frame-ancestors 'self'). Nothing in it acts on the post: no menu, comments or action
// panel, polls are not votable, links lead nowhere (layouts/preview.vue), embeds stay click-to-load. Someone else's
// post is not found here; search engines are told not to index the page.
import PostView from '~/components/post/PostView.vue'
import { lookUpPost, type PostLookup } from '~/api/posts'
import { isEmptyDocument, type PostDocument } from '~/editor/document'
import { t } from '../i18n'

definePageMeta({ path: '/write/preview/:id', layout: 'preview', preview: true })

const route = useRoute()
const { $api } = useNuxtApp()
const id = computed(() => String(route.params.id))

const { data, pending, refresh } = await useAsyncData(
  () => `post-preview:${id.value}`,
  async (): Promise<PostLookup> => {
    const found = import.meta.server
      ? await lookUpPost($api, id.value, useRequestEvent()?.context.auth?.accountId ?? null)
      : await $fetch<PostLookup>('/bff/post', { query: { post: id.value } }).catch((): PostLookup => ({
          status: 'error',
        }))
    // The preview is the author's: another's post, published or not, is not shown here.
    return found.status === 'found' && !found.own ? { status: 'not-found' } : found
  },
)

const state = computed(() => (pending.value || !data.value ? { status: 'loading' as const } : data.value))
const empty = computed(
  () => state.value.status === 'found' && isEmptyDocument(state.value.post.body as unknown as PostDocument),
)

useHead({
  title: t('editor.previewTitle'),
  meta: [{ name: 'robots', content: 'noindex' }],
})
</script>

<template>
  <p v-if="empty" class="write-preview__empty" data-testid="preview-empty">{{ t('editor.previewEmpty') }}</p>
  <PostView v-else :state="state" preview @retry="refresh()" />
</template>

<style scoped>
.write-preview__empty {
  margin: 0;
  padding: var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
  color: var(--color-muted);
}
</style>
