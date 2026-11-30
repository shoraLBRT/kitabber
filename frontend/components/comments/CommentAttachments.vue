<script setup lang="ts">
// The pictures and the video of a comment (E09-10, ADR-0139) under its text. A picture is a button that opens the
// full-screen viewer (ImageViewer, ADR-0134) at it, paging through the comment's pictures; one picture keeps its
// proportions, several stand as square tiles in two columns. A GIF is a picture: the media service delivers it as an
// animated WebP, and once its looping video is ready (ADR-0164) a muted loop over it. A video is the player (VideoPlayer, ADR-0137): its poster until it is pressed, never playing by itself.
import { computed, inject, ref } from 'vue'
import UiImage from '../ui/UiImage.vue'
import ImageViewer from '../post/ImageViewer.vue'
import VideoPlayer from '../post/VideoPlayer.vue'
import { imageLoopOf, videoMasterPath, videoPosterPath } from '../../api/media'
import type { CommentAttachment } from '../../api/comments'
import { apiBaseKey } from '../../utils/post-blocks'
import type { ViewerPicture } from '../../types/ui'
import { t } from '../../i18n'

const props = defineProps<{ attachments: readonly CommentAttachment[] }>()

const apiBase = inject(apiBaseKey, '')
const images = computed(() => props.attachments.filter((item) => item.kind === 'image'))
const video = computed(() => props.attachments.find((item) => item.kind === 'video') ?? null)

const nameOf = (index: number) =>
  images.value.length === 1
    ? t('comments.attachmentPhoto')
    : t('post.galleryPhoto', { number: index + 1, count: images.value.length })

const pictures = computed<ViewerPicture[]>(() =>
  images.value.map((image, index) => ({
    sources: image.sources,
    preview: image.preview,
    width: image.width ?? 1,
    height: image.height ?? 1,
    alt: nameOf(index),
  })),
)

const viewerOpen = ref(false)
const viewerIndex = ref(0)

function openViewer(index: number) {
  viewerIndex.value = index
  viewerOpen.value = true
}
</script>

<template>
  <div class="comment-attachments" data-testid="comment-attachments">
    <div v-if="images.length > 0" class="comment-attachments__images" :data-count="images.length">
      <button
        v-for="(image, index) in images"
        :key="image.media"
        type="button"
        class="comment-attachments__open"
        data-testid="comment-attachment-open"
        :aria-label="t('viewer.open', { name: nameOf(index) })"
        @click="openViewer(index)"
      >
        <UiImage
          class="comment-attachments__picture"
          data-testid="comment-attachment-image"
          :sources="image.sources"
          :preview="image.preview"
          :loop="imageLoopOf(image.loop, apiBase)"
          sizes="(max-width: 720px) 50vw, 320px"
          :width="image.width ?? 1"
          :height="image.height ?? 1"
          :alt="nameOf(index)"
          :fit="images.length === 1 ? 'contain' : 'cover'"
        />
      </button>
    </div>
    <div v-if="video" class="comment-attachments__video" data-testid="comment-attachment-video">
      <VideoPlayer
        :master="apiBase + videoMasterPath(video.media)"
        :poster="apiBase + videoPosterPath(video.media)"
      />
    </div>
    <ImageViewer
      v-if="pictures.length > 0"
      v-model:open="viewerOpen"
      v-model:index="viewerIndex"
      :pictures="pictures"
    />
  </div>
</template>

<style scoped>
.comment-attachments {
  margin-top: var(--space-2);
}

.comment-attachments__images {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-1);
  max-width: var(--size-aside);
}

.comment-attachments__images[data-count='1'] {
  grid-template-columns: minmax(0, 1fr);
}

.comment-attachments__open {
  display: block;
  width: 100%;
  margin: 0;
  padding: 0;
  overflow: hidden;
  border: 0;
  border-radius: var(--radius-md);
  background: none;
  color: inherit;
  cursor: zoom-in;
}

.comment-attachments__open:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

/* Several pictures are square tiles; one keeps its proportions, at most the width of the aside high. */
.comment-attachments__images:not([data-count='1']) .comment-attachments__picture {
  aspect-ratio: 1;
}

.comment-attachments__images[data-count='1'] .comment-attachments__picture {
  max-height: var(--size-aside);
}

.comment-attachments__video {
  max-width: calc(var(--size-aside) * 1.5);
}
</style>
