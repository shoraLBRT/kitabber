<script setup lang="ts">
// The settings of publishing in the editor (E05-24, FR-EDITOR, docs/ui/editor.md, ADR-0150): the post's own cover and
// who may comment. The cover is one picture the author uploads like the «Фото» block; it shows on the post's card in a
// feed and in the preview of a link to it. «Комментарии» are everyone's, the subscribers' only, or no one's; the author
// always comments, and the server checks it on every comment. «Скрыть от поисковиков» (ADR-0228) asks search engines not
// to index the post; readers see it as before. All of them go to the draft with the text (autosave).
import { ChevronDown, ImagePlus, X } from 'lucide-vue-next'
import { computed, onBeforeUnmount, ref } from 'vue'
import UiImage from '../ui/UiImage.vue'
import UiMenu from '../ui/UiMenu.vue'
import { commentPolicies, type CommentPolicy } from '../../api/posts'
import type { ImageUpload } from '../../editor/image'
import type { ImageSource } from '../../types/ui'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** Uploads the picked picture (the «Фото» block's upload). Without it there is no cover to add. */
    upload?: (file: File) => Promise<ImageUpload>
    /** The cover's sources from the server, for a draft opened with one. */
    sources?: readonly ImageSource[]
  }>(),
  { upload: undefined, sources: () => [] },
)

const cover = defineModel<string | null>('cover', { required: true })
const comments = defineModel<CommentPolicy>('comments', { required: true })
const noIndex = defineModel<boolean>('noIndex', { default: false })

const input = ref<HTMLInputElement>()
const uploading = ref(false)
const failed = ref(false)
// The picture picked in this page, shown from the browser until the page is opened again.
const local = ref<{ media: string; url: string } | null>(null)

const localUrl = computed(() => (local.value && local.value.media === cover.value ? local.value.url : null))
const shownSources = computed(() => (cover.value && !localUrl.value ? props.sources : []))

const policyItems = computed(() =>
  commentPolicies.map((policy) => ({ id: policy, label: t(`editor.commentPolicy.${policy}`) })),
)
const policyName = computed(() => t(`editor.commentPolicy.${comments.value}`))

function forgetLocal() {
  if (local.value) URL.revokeObjectURL(local.value.url)
  local.value = null
}

async function pick(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  ;(event.target as HTMLInputElement).value = ''
  if (!file || !props.upload) return
  uploading.value = true
  failed.value = false
  try {
    const result = await props.upload(file)
    if (result.status !== 'uploaded') {
      failed.value = true
      return
    }
    forgetLocal()
    local.value = { media: result.media, url: URL.createObjectURL(file) }
    cover.value = result.media
  } catch {
    failed.value = true
  } finally {
    uploading.value = false
  }
}

function remove() {
  forgetLocal()
  cover.value = null
}

function choosePolicy(id: string) {
  comments.value = commentPolicies.find((policy) => policy === id) ?? 'everyone'
}

onBeforeUnmount(forgetLocal)
</script>

<template>
  <div class="post-settings" data-testid="editor-settings">
    <div v-if="cover" class="post-settings__cover" data-testid="editor-cover">
      <img
        v-if="localUrl"
        class="post-settings__picture"
        :src="localUrl"
        :alt="t('editor.cover')"
        data-testid="editor-cover-picture"
      />
      <UiImage
        v-else-if="shownSources.length > 0"
        class="post-settings__picture"
        :sources="shownSources"
        sizes="160px"
        :width="1200"
        :height="630"
        :alt="t('editor.cover')"
      />
      <span v-else class="post-settings__chosen">{{ t('editor.coverChosen') }}</span>
      <button
        type="button"
        class="post-settings__remove"
        :aria-label="t('editor.coverRemove')"
        data-testid="editor-cover-remove"
        @click="remove"
      >
        <X aria-hidden="true" />
      </button>
    </div>
    <button
      v-if="upload"
      type="button"
      class="post-settings__button"
      :disabled="uploading"
      :title="t('editor.coverHint')"
      data-testid="editor-cover-add"
      @click="input?.click()"
    >
      <ImagePlus class="post-settings__icon" aria-hidden="true" />
      {{ uploading ? t('editor.coverUploading') : cover ? t('editor.coverChange') : t('editor.coverAdd') }}
    </button>
    <input
      ref="input"
      type="file"
      accept="image/jpeg,image/png,image/gif,image/webp"
      class="post-settings__input"
      data-testid="editor-cover-input"
      @change="pick"
    />
    <UiMenu
      :items="policyItems"
      :label="t('editor.commentsLabel', { name: policyName })"
      data-testid="editor-comments"
      @select="choosePolicy"
    >
      <template #trigger>
        <span>{{ t('editor.comments', { name: policyName }) }}</span>
        <ChevronDown class="post-settings__icon" aria-hidden="true" />
      </template>
    </UiMenu>
    <label class="post-settings__option" :title="t('editor.noIndexHint')">
      <input v-model="noIndex" type="checkbox" class="post-settings__check" data-testid="editor-no-index" />
      {{ t('editor.noIndex') }}
    </label>
    <p v-if="failed" class="post-settings__error" role="alert" data-testid="editor-cover-error">
      {{ t('editor.coverFailed') }}
    </p>
  </div>
</template>

<style scoped>
.post-settings {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
  margin: 0 0 var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post-settings__cover {
  position: relative;
  width: calc(var(--size-aside) / 2);
  overflow: hidden;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  aspect-ratio: 1200 / 630;
}

.post-settings__picture {
  display: block;
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.post-settings__chosen {
  display: flex;
  align-items: center;
  justify-content: center;
  height: 100%;
  padding: var(--space-2);
  text-align: center;
}

.post-settings__remove {
  position: absolute;
  top: var(--space-1);
  right: var(--space-1);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: var(--size-touch);
  height: var(--size-touch);
  padding: 0;
  border: 0;
  border-radius: var(--radius-full);
  background: var(--color-surface);
  color: var(--color-text);
  cursor: pointer;
}

.post-settings__remove svg,
.post-settings__icon {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
}

.post-settings__button {
  display: inline-flex;
  align-items: center;
  gap: var(--space-1);
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: inherit;
  font: inherit;
  cursor: pointer;
}

.post-settings__button:hover {
  color: var(--color-text);
}

.post-settings__option {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  cursor: pointer;
}

.post-settings__option:hover {
  color: var(--color-text);
}

.post-settings__check {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.post-settings__input {
  display: none;
}

.post-settings__error {
  flex-basis: 100%;
  margin: 0;
  color: var(--color-danger);
}
</style>
