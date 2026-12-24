<script setup lang="ts">
// The blocks of a post drawn for reading (E07-03, FR-POST, docs/ui/post.md, ADR-0045): one renderer for the post page,
// the feed and the preview, drawn on the server. Semantic markup: a paragraph is `p`, a heading `h2` or `h3` with its
// anchor (ADR-0031; the post's title is the page's `h1`), a list `ul` or `ol` with nested lists, a quote a `figure`
// with `blockquote` and `figcaption`, a delimiter `hr`. A block the renderer does not know is a placeholder.
// An image (E05-06, ADR-0049) is a `figure` with the picture (UiImage: its place held by the block's size, the
// sources from PostView.images, the blurred stand-in from PostView.imagePreviews, ADR-0067) and its caption. A gallery
// (E05-12, ADR-0133) is a `figure` with rows of one to three pictures by count (utils/gallery-layout.ts), each in a
// tile of fixed proportions (the picture cropped to fill it; one picture alone keeps its own), and one caption.
// Every block of text and every caption is `dir="auto"` (E02-14, ADR-0068; a quote takes its direction from its text,
// its caption has its own): a block that starts with Arabic letters is drawn right to left, its line on the right and
// its punctuation where Arabic puts it, the rest left to right.
// A photo or any picture of a gallery is a button that opens the full-screen viewer (E06-05, ADR-0134) over the page:
// a gallery's pictures are paged in reading order from the one pressed, a photo alone is not paged.
// A video (E06-14, ADR-0136) is a `figure` with its player (E06-07, ADR-0137: the poster in a 16:9 frame, then HLS
// with its controls) and its caption; in a feed (`feed`) the most visible video plays muted while in view.
// An embed (E05-14, ADR-0140) is a `figure` with EmbedFrame (a facade, then a sandboxed iframe of the service, or a
// card for a link the allow list does not embed) and its caption.
// A link card (E05-13, ADR-0144) is LinkCard: the picture the server copied, the site, the title and the description,
// one link out; a link without a card is a plain address.
// A code block (E05-15, ADR-0145) is CodeBlock: the code as escaped plain text, highlighted lazily once on screen.
// A poll (E05-16, ADR-0146) is PollBlock: the question and options from the document, the votes from the Polls API.
// A callout, a warning and a spoiler (E05-17, ADR-0147) are NoteBlock: a box of its kind; a spoiler's text is drawn only
// once the reader opens it, so find-in-page does not find it before.
// A formula (E05-26, ADR-0151) is FormulaBlock: the MathML the site's server drew, or the LaTeX source as text.
// A person (E05-19, ADR-0159) is PersonBlock: a `figure` with the round photo and the name and caption in its
// `figcaption`; a number is NumberBlock: the value in large type over its caption.
// An embedded post (E05-20, ADR-0160) is EmbeddedPostCard: the card PostView.embeddedPosts holds for it, or a placeholder.
// A table (E05-28, ADR-0153) is TableBlock: a `<table>` with its heading row in `thead`, scrolling sideways inside the block.
// Footnotes (E05-27, ADR-0152): a marker is its number in `sup`, a link to the footnote; the list at the end is
// FootnoteList, each footnote with a link back to its marker.
import { computed, inject, ref } from 'vue'
import CodeBlock from './CodeBlock.vue'
import PollBlock from './PollBlock.vue'
import NoteBlock from './NoteBlock.vue'
import FormulaBlock from './FormulaBlock.vue'
import TableBlock from './TableBlock.vue'
import PersonBlock from './PersonBlock.vue'
import EmbeddedPostCard from './EmbeddedPostCard.vue'
import type { components } from '../../api/schema'
import NumberBlock from './NumberBlock.vue'
import FootnoteList from './FootnoteList.vue'
import ImageViewer from './ImageViewer.vue'
import VideoPlayer from './VideoPlayer.vue'
import EmbedFrame from './EmbedFrame.vue'
import LinkCard from './LinkCard.vue'
import PostList from './PostList.vue'
import UiImage from '../ui/UiImage.vue'
import { imageLoopOf } from '../../api/media'
import type { ImagePreview, ImageSource, ViewerPicture } from '../../types/ui'
import { apiBaseKey, viewBlocks } from '../../utils/post-blocks'
import type { Mentions } from '../../utils/inline-html'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    document: unknown
    /** The sources of the post's pictures by file id (PostView.images). */
    images?: Readonly<Record<string, readonly ImageSource[]>>
    /** The blurred stand-ins of the pictures by file id (PostView.imagePreviews). */
    previews?: Readonly<Record<string, ImagePreview>>
    /** The looping videos of the animated GIFs by file id (PostView.imageLoops, ADR-0164). */
    loops?: Readonly<Record<string, components['schemas']['ImageLoop']>> | null
    /** The blogs the text mentions, as they are now (PostView.mentions, ADR-0148). */
    mentions?: Mentions
    /** The cards of the posts the body embeds, as the server drew them for the reader (PostView.embeddedPosts, ADR-0160). */
    embeddedPosts?: Readonly<Record<string, components['schemas']['EmbeddedPostView']>> | null
    /** Drawn in a feed: a video may play by itself, muted, while in view (ADR-0137). */
    feed?: boolean
  }>(),
  {
    images: () => ({}),
    previews: () => ({}),
    loops: null,
    mentions: () => ({}),
    embeddedPosts: null,
    feed: false,
  },
)

/** The text column is at most --size-measure (680 px) wide; on a phone the picture takes the screen's width. */
const imageSizes = '(max-width: 720px) 100vw, 680px'

/** A picture of a gallery row of `size` takes that share of the column, less the gaps (E05-12, ADR-0133). */
const gallerySizes = (size: number) =>
  size <= 1 ? imageSizes : `(max-width: 720px) ${Math.ceil(100 / size)}vw, ${Math.ceil(680 / size)}px`

// In a feed many posts share one page, so footnotes there have no ids to jump between (ADR-0152).
const blocks = computed(() => viewBlocks(props.document, props.mentions, { anchors: !props.feed }))

const apiBase = inject(apiBaseKey, '')
const loopOf = (media: string) => imageLoopOf(props.loops?.[media], apiBase)

type Block = ReturnType<typeof viewBlocks>[number]

const viewerOpen = ref(false)
const viewerIndex = ref(0)
const viewerPictures = ref<ViewerPicture[]>([])
const viewerCaption = ref('')

/** The caption's text without its markup, for the alt text of the picture in the viewer. */
function plainText(html: string): string {
  if (!html || typeof document === 'undefined') return ''
  const node = document.createElement('div')
  node.innerHTML = html
  // A formula in the line is read by its source, not by the glyphs of its drawing (ADR-0151).
  node.querySelectorAll('[data-formula]').forEach((formula) => {
    formula.replaceWith(formula.getAttribute('data-formula') ?? '')
  })
  return node.textContent?.trim() ?? ''
}

function openViewer(block: Block, at = 0) {
  if (block.kind === 'image') {
    viewerPictures.value = [
      {
        sources: props.images[block.media] ?? [],
        preview: props.previews[block.media],
        width: block.width,
        height: block.height,
        alt: plainText(block.caption) || t('post.photo'),
      },
    ]
  } else if (block.kind === 'gallery') {
    viewerPictures.value = block.rows
      .flat()
      .sort((a, b) => a.index - b.index)
      .map((picture) => ({
        sources: props.images[picture.media] ?? [],
        preview: props.previews[picture.media],
        width: picture.width,
        height: picture.height,
        alt: t('post.galleryPhoto', { number: picture.index + 1, count: block.count }),
      }))
  } else return
  viewerCaption.value = block.caption
  viewerIndex.value = at
  viewerOpen.value = true
}

// A hashtag (E11-08, ADR-0120) and a mention (E05-21, ADR-0148) are links drawn by v-html: a plain click moves inside the app,
// with no reload, as a NuxtLink would; a click to open it elsewhere stays the browser's.
function openTag(event: MouseEvent) {
  const link = (event.target as Element | null)?.closest?.('a.hashtag, a.mention')
  if (!link || event.defaultPrevented || event.button !== 0) return
  if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
  event.preventDefault()
  event.stopPropagation()
  void navigateTo(link.getAttribute('href')!)
}
</script>

<!-- eslint-disable vue/no-v-html -- every text is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <div class="post-blocks" data-testid="post-blocks" @click="openTag">
    <p v-if="blocks.length === 0" class="post-blocks__empty" data-testid="post-blocks-empty">
      {{ t('post.empty') }}
    </p>
    <template v-for="block in blocks" :key="block.key">
      <p v-if="block.kind === 'paragraph'" class="post-blocks__text" dir="auto" v-html="block.html" />
      <h2
        v-else-if="block.kind === 'header' && block.level === 2"
        :id="block.anchor"
        tabindex="-1"
        class="post-blocks__heading post-blocks__heading--h2"
        dir="auto"
        v-html="block.html"
      />
      <h3
        v-else-if="block.kind === 'header'"
        :id="block.anchor"
        tabindex="-1"
        class="post-blocks__heading post-blocks__heading--h3"
        dir="auto"
        v-html="block.html"
      />
      <PostList v-else-if="block.kind === 'list'" :ordered="block.ordered" :items="block.items" />
      <figure v-else-if="block.kind === 'quote'" class="post-blocks__quote" dir="auto">
        <blockquote class="post-blocks__quote-text"><p v-html="block.html" /></blockquote>
        <figcaption
          v-if="block.caption"
          class="post-blocks__quote-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <hr v-else-if="block.kind === 'delimiter'" class="post-blocks__delimiter" />
      <figure v-else-if="block.kind === 'image'" class="post-blocks__image" data-testid="post-block-image">
        <button
          type="button"
          class="post-blocks__open"
          data-testid="post-image-open"
          :aria-label="t('viewer.open', { name: t('post.photo') })"
          @click="openViewer(block)"
        >
          <UiImage
            class="post-blocks__picture"
            :sources="images[block.media] ?? []"
            :preview="previews[block.media]"
            :loop="loopOf(block.media)"
            :sizes="imageSizes"
            :width="block.width"
            :height="block.height"
            :alt="block.caption ? '' : t('post.photo')"
            fit="contain"
          />
        </button>
        <figcaption
          v-if="block.caption"
          class="post-blocks__image-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <figure
        v-else-if="block.kind === 'gallery'"
        class="post-blocks__gallery"
        data-testid="post-block-gallery"
        :data-count="block.count"
      >
        <div class="post-blocks__gallery-grid">
          <div
            v-for="(row, r) in block.rows"
            :key="r"
            class="post-blocks__gallery-row"
            data-testid="post-gallery-row"
            :data-size="row.length"
          >
            <button
              v-for="picture in row"
              :key="picture.index"
              type="button"
              class="post-blocks__open post-blocks__gallery-tile"
              data-testid="post-gallery-open"
              :aria-label="
                t('viewer.open', {
                  name: t('post.galleryPhoto', { number: picture.index + 1, count: block.count }),
                })
              "
              @click="openViewer(block, picture.index)"
            >
              <UiImage
                class="post-blocks__gallery-picture"
                data-testid="post-gallery-picture"
                :sources="images[picture.media] ?? []"
                :preview="previews[picture.media]"
                :loop="loopOf(picture.media)"
                :sizes="gallerySizes(row.length)"
                :width="picture.width"
                :height="picture.height"
                :alt="t('post.galleryPhoto', { number: picture.index + 1, count: block.count })"
                :fit="block.count === 1 ? 'contain' : 'cover'"
              />
            </button>
          </div>
        </div>
        <figcaption
          v-if="block.caption"
          class="post-blocks__image-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <figure v-else-if="block.kind === 'video'" class="post-blocks__video" data-testid="post-block-video">
        <VideoPlayer :master="apiBase + block.master" :poster="apiBase + block.poster" :feed="feed" />
        <figcaption
          v-if="block.caption"
          class="post-blocks__image-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <figure v-else-if="block.kind === 'audio'" class="post-blocks__audio" data-testid="post-block-audio">
        <audio
          class="post-blocks__audio-player"
          :src="apiBase + block.src"
          controls
          preload="none"
          :aria-label="t('post.audio')"
          data-testid="post-audio-player"
        />
        <figcaption
          v-if="block.caption"
          class="post-blocks__image-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <div v-else-if="block.kind === 'file'" class="post-blocks__file" data-testid="post-block-file">
        <span class="post-blocks__file-type" :data-type="block.type" aria-hidden="true">{{
          block.label
        }}</span>
        <span class="post-blocks__file-text">
          <span class="post-blocks__file-name" dir="auto" data-testid="post-file-name">{{ block.name }}</span>
          <span class="post-blocks__file-size" data-testid="post-file-size">{{ block.size }}</span>
        </span>
        <a
          class="post-blocks__file-download"
          :href="apiBase + block.href"
          :download="block.name"
          rel="nofollow"
          :aria-label="t('post.fileDownloadLabel', { name: block.name, size: block.size })"
          data-testid="post-file-download"
          >{{ t('post.fileDownload') }}</a
        >
      </div>
      <figure v-else-if="block.kind === 'embed'" class="post-blocks__video" data-testid="post-block-embed">
        <EmbedFrame
          :service="block.service"
          :player="block.player"
          :shape="block.shape"
          :url="block.url"
          :host="block.host"
          :title="block.title"
        />
        <figcaption
          v-if="block.caption"
          class="post-blocks__image-caption"
          dir="auto"
          v-html="block.caption"
        />
      </figure>
      <LinkCard
        v-else-if="block.kind === 'link'"
        :url="block.url"
        :host="block.host"
        :title="block.title"
        :description="block.description"
        :site-name="block.siteName"
        :sources="block.image ? (images[block.image] ?? []) : []"
        :preview="block.image ? (previews[block.image] ?? null) : null"
        data-testid="post-block-link"
      />
      <CodeBlock v-else-if="block.kind === 'code'" :code="block.code" :language="block.language" />
      <PollBlock v-else-if="block.kind === 'poll'" :poll="block.poll" />
      <NoteBlock v-else-if="block.kind === 'note'" :note="block.note" :html="block.html" />
      <FormulaBlock v-else-if="block.kind === 'formula'" :latex="block.latex" :html="block.html" />
      <TableBlock v-else-if="block.kind === 'table'" :headings="block.headings" :rows="block.rows" />
      <PersonBlock
        v-else-if="block.kind === 'person'"
        :name="block.name"
        :caption="block.caption"
        :sources="block.photo ? (images[block.photo] ?? []) : []"
        :preview="block.photo ? (previews[block.photo] ?? null) : null"
      />
      <NumberBlock v-else-if="block.kind === 'number'" :value="block.value" :caption="block.caption" />
      <EmbeddedPostCard
        v-else-if="block.kind === 'embeddedPost'"
        :card="embeddedPosts?.[block.post] ?? null"
      />
      <FootnoteList v-else-if="block.kind === 'footnotes'" :items="block.items" :anchors="block.anchors" />
      <p
        v-else
        class="post-blocks__unknown"
        role="note"
        data-testid="post-block-unknown"
        :data-block-type="block.type || undefined"
      >
        {{ t('post.unknownBlock') }}
      </p>
    </template>
    <ImageViewer
      v-if="viewerPictures.length > 0"
      v-model:open="viewerOpen"
      v-model:index="viewerIndex"
      :pictures="viewerPictures"
      :caption="viewerCaption"
    />
  </div>
</template>

<style scoped>
.post-blocks {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
  max-width: var(--size-measure);
  font-family: var(--font-family-reading);
  font-size: var(--font-size-reading);
  line-height: var(--line-height-reading);
}

/* The reading font and size (E02-09, ADR-0230) are of the text: what is pressed or played keeps the interface's,
   and so do the site's own notes. */
.post-blocks__empty,
.post-blocks__unknown,
.post-blocks__file,
.post-blocks :deep(.code-block),
.post-blocks :deep(.embed-frame),
.post-blocks :deep(.embedded-post),
.post-blocks :deep(.link-card),
.post-blocks :deep(.poll-block),
.post-blocks :deep(.video-player),
.post-blocks :deep(.image-viewer) {
  font-family: var(--font-family-sans);
  font-size: var(--font-size-reading-medium);
}

.post-blocks__text,
.post-blocks__heading,
.post-blocks__empty,
.post-blocks__unknown {
  margin: 0;
  overflow-wrap: anywhere;
}

.post-blocks__heading {
  margin-block-start: var(--space-2);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
  /* The table of contents (E07-15, ADR-0154) scrolls a heading clear of the header and moves the focus to it. */
  scroll-margin-top: calc(var(--space-16) + var(--space-4));
}

.post-blocks__heading:focus:not(:focus-visible) {
  outline: none;
}

/* docs/ui/post.md: subheadings H2 at --font-size-2xl, H3 at --font-size-xl. */
.post-blocks__heading--h2 {
  font-size: var(--font-size-2xl);
}

.post-blocks__heading--h3 {
  font-size: var(--font-size-xl);
}

/* The quote as in the editor (E05-05): a line on the start side, the caption under it in a smaller muted type. */
.post-blocks__quote {
  margin: 0;
  padding-block: var(--space-2);
  padding-inline-start: var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-border);
}

.post-blocks__quote-text {
  margin: 0;
}

.post-blocks__quote-text p {
  margin: 0;
  overflow-wrap: anywhere;
}

.post-blocks__quote-caption {
  padding-block-start: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.post-blocks__image {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
}

.post-blocks__picture {
  width: 100%;
  height: auto;
  border-radius: var(--radius-md);
}

/* A picture is a button that opens the viewer (E06-05): no button look, the picture's own box. */
.post-blocks__open {
  display: block;
  width: 100%;
  margin: 0;
  padding: 0;
  border: 0;
  border-radius: var(--radius-md);
  background: none;
  color: inherit;
  cursor: zoom-in;
}

.post-blocks__open:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.post-blocks__image-caption {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-align: center;
  overflow-wrap: anywhere;
}

/* Video (E06-14, ADR-0136): the player (VideoPlayer, ADR-0137) over its caption. */
.post-blocks__video {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
}

/* Audio (E05-18, ADR-0158): the browser's own player at the column's width over its caption. */
.post-blocks__audio {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
}

.post-blocks__audio-player {
  width: 100%;
  min-height: var(--size-touch);
}

/* File (E05-18, ADR-0158): the type's badge, the name and size, «Скачать»; on a phone the name wraps, the button stays. */
.post-blocks__file {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.post-blocks__file-type {
  flex: none;
  display: grid;
  place-items: center;
  width: var(--size-touch);
  height: var(--size-touch);
  border-radius: var(--radius-sm);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font-size: var(--font-size-xs);
  font-weight: var(--font-weight-bold);
}

.post-blocks__file-text {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
}

.post-blocks__file-name {
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.post-blocks__file-size {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post-blocks__file-download {
  flex: none;
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
}

.post-blocks__file-download:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

/* Gallery (E05-12, ADR-0133): rows of equal tiles; a wide tile over a row of two or three, squares in a row of two or
   three. A gallery of one keeps the picture's proportions. */
.post-blocks__gallery {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
}

.post-blocks__gallery-grid {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  overflow: hidden;
  border-radius: var(--radius-md);
}

.post-blocks__gallery-row {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: var(--space-1);
}

.post-blocks__gallery-row[data-size='2'] {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

.post-blocks__gallery-row[data-size='3'] {
  grid-template-columns: repeat(3, minmax(0, 1fr));
}

.post-blocks__gallery-tile {
  min-width: 0;
  aspect-ratio: 1;
}

/* The grid clips its corners: a tile's focus ring is drawn inside it. */
.post-blocks__gallery-tile:focus-visible {
  border-radius: 0;
  outline-offset: calc(-2 * var(--size-focus-ring));
}

.post-blocks__gallery-row[data-size='1'] .post-blocks__gallery-tile {
  aspect-ratio: 16 / 9;
}

.post-blocks__gallery[data-count='1'] .post-blocks__gallery-tile {
  aspect-ratio: auto;
}

.post-blocks__gallery-picture {
  width: 100%;
  height: 100%;
}

.post-blocks__gallery[data-count='1'] .post-blocks__gallery-picture {
  height: auto;
}

/* The delimiter as in the editor (E05-05): three dots drawn by styles over an empty rule. */
.post-blocks__delimiter {
  margin: 0;
  padding-block: var(--space-4);
  border: 0;
  color: var(--color-muted);
  line-height: var(--line-height-tight);
  text-align: center;
}

.post-blocks__delimiter::before {
  content: '* * *';
  letter-spacing: var(--space-2);
}

.post-blocks__empty,
.post-blocks__unknown {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post-blocks__unknown {
  padding: var(--space-3);
  border: var(--size-border) dashed var(--color-border-strong);
  border-radius: var(--radius-md);
}

.post-blocks :deep(a) {
  color: var(--color-accent);
}

.post-blocks :deep(a:hover) {
  color: var(--color-accent-hover);
}

.post-blocks :deep(mark) {
  background: color-mix(in srgb, var(--color-warning) 30%, transparent);
  color: inherit;
}

/* A mention (ADR-0148): the blog's current name; a blog that is gone is plain muted text. */
.post-blocks :deep(.mention) {
  text-decoration: none;
}

.post-blocks :deep(.mention--gone) {
  color: var(--color-muted);
}

/* A footnote marker (ADR-0152): its number, a link to the footnote; the page scrolls it clear of the header. */
.post-blocks :deep(.footnote-ref) {
  line-height: var(--line-height-tight);
}

.post-blocks :deep(.footnote-ref a) {
  padding-inline: var(--space-0);
  text-decoration: none;
  scroll-margin-top: calc(var(--space-16) + var(--space-4));
}
</style>
