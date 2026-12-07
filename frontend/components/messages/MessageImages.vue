<script setup lang="ts">
// The pictures of a private message (E13-04, ADR-0215) in its bubble: a picture is a button that opens the full-screen
// viewer (ImageViewer, ADR-0134) at it, paging through the message's pictures. One picture keeps its proportions,
// several stand as square tiles in two columns; the place is held by the size the API gives, so the dialog does not
// jump. The bytes come from the site's own address with the person's session (server/routes/bff/dialogs/[id]/images):
// the address alone opens nothing. A picture still being sent is shown from the picked file; one that can no longer be
// shown (held for a moderator, removed by a check) is a placeholder that says so.
import { computed, ref } from 'vue'
import UiImage from '../ui/UiImage.vue'
import ImageViewer from '../post/ImageViewer.vue'
import { messageImageUrl, type ChatImage } from '../../api/messages'
import type { ViewerPicture } from '../../types/ui'
import { t } from '../../i18n'

const props = defineProps<{ dialogId: string; images: readonly ChatImage[] }>()

const items = computed(() => {
  let place = 0
  return props.images.map((image, index) => ({
    image,
    url: image.available ? (image.local ?? messageImageUrl(props.dialogId, image.id)) : null,
    // The place among the pictures of the viewer, which holds only those that can be shown.
    place: image.available ? place++ : -1,
    name:
      props.images.length === 1
        ? t('messages.dialog.photo')
        : t('post.galleryPhoto', { number: index + 1, count: props.images.length }),
  }))
})

const pictures = computed<ViewerPicture[]>(() =>
  items.value.flatMap(({ image, url, name }) =>
    url
      ? [
          {
            sources: [{ url, width: image.width }],
            preview: image.preview,
            width: image.width,
            height: image.height,
            alt: name,
          },
        ]
      : [],
  ),
)

const viewerOpen = ref(false)
const viewerIndex = ref(0)

function openViewer(index: number) {
  viewerIndex.value = index
  viewerOpen.value = true
}
</script>

<template>
  <div class="message-images" :data-count="images.length" data-testid="message-images">
    <template v-for="item in items" :key="item.image.id">
      <button
        v-if="item.url"
        type="button"
        class="message-images__open"
        data-testid="message-image-open"
        :aria-label="t('viewer.open', { name: item.name })"
        @click="openViewer(item.place)"
      >
        <UiImage
          class="message-images__picture"
          data-testid="message-image"
          :src="item.url"
          :preview="item.image.preview"
          :width="item.image.width"
          :height="item.image.height"
          :alt="item.name"
          :fit="images.length === 1 ? 'contain' : 'cover'"
        />
      </button>
      <p v-else class="message-images__missing" data-testid="message-image-missing">
        {{ t('messages.dialog.photoMissing') }}
      </p>
    </template>
    <ImageViewer
      v-if="pictures.length > 0"
      v-model:open="viewerOpen"
      v-model:index="viewerIndex"
      :pictures="pictures"
    />
  </div>
</template>

<style scoped>
/* The bubble is as wide as its content: the width is set here, so a picture holds its place before it loads. */
.message-images {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--space-1);
  width: var(--size-aside);
  max-width: 100%;
}

.message-images[data-count='1'] {
  grid-template-columns: minmax(0, 1fr);
}

.message-images__open {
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

.message-images__open:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.message-images:not([data-count='1']) .message-images__picture {
  aspect-ratio: 1;
}

.message-images[data-count='1'] .message-images__picture {
  max-height: var(--size-aside);
}

.message-images__missing {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: calc(var(--size-touch) * 2);
  margin: 0;
  padding: var(--space-2);
  border: var(--size-border) dashed var(--color-border-strong);
  border-radius: var(--radius-md);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-align: center;
}
</style>
