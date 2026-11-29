<script setup lang="ts">
// The list of footnotes at the end of a post (E05-27, ADR-0152, docs/ui/post.md): «Источники», then each footnote
// by its number — its text and the link to its source — with «↩» back to its first marker. DPUB-ARIA roles: the list
// is `doc-endnotes`, a footnote `doc-endnote`, the way back `doc-backlink`. The link to a source is user content:
// `rel="noopener noreferrer nofollow ugc"`. In a feed (`anchors` false) the list has no ids and no way back, as many
// posts share one page there.
import { useId } from 'vue'
import type { FootnoteItem } from '../../utils/post-blocks'
import { footnoteAnchor, footnoteRefAnchor } from '../../utils/post-blocks'
import { t } from '../../i18n'

defineProps<{ items: FootnoteItem[]; anchors: boolean }>()

const titleId = useId()

/** The rel of a source: user content, not endorsed, not given the opener (ADR-0023). */
const sourceRel = 'noopener noreferrer nofollow ugc'
</script>

<!-- eslint-disable vue/no-v-html -- the text of a footnote is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <section
    v-if="items.length > 0"
    class="footnotes"
    role="doc-endnotes"
    :aria-labelledby="titleId"
    data-testid="post-footnotes"
  >
    <h2 :id="titleId" class="footnotes__title">{{ t('footnotes.title') }}</h2>
    <ol class="footnotes__list">
      <li
        v-for="item in items"
        :id="anchors ? footnoteAnchor(item.number) : undefined"
        :key="item.number"
        class="footnotes__item"
        role="doc-endnote"
        data-testid="post-footnote"
      >
        <span class="footnotes__number" aria-hidden="true">{{ item.number }}.</span>
        <span class="footnotes__body" dir="auto">
          <span v-if="item.html" class="footnotes__text" v-html="item.html" />
          <a
            v-if="item.url"
            class="footnotes__source"
            :href="item.url"
            :rel="sourceRel"
            target="_blank"
            data-testid="post-footnote-source"
            >{{ item.url }}</a
          >
          <a
            v-if="anchors"
            class="footnotes__back"
            :href="`#${footnoteRefAnchor(item.number)}`"
            role="doc-backlink"
            :aria-label="t('footnotes.back', { number: item.number })"
            data-testid="post-footnote-back"
            >↩</a
          >
        </span>
      </li>
    </ol>
  </section>
</template>

<style scoped>
.footnotes {
  margin-top: var(--space-4);
  padding-top: var(--space-3);
  border-top: var(--size-border) solid var(--color-border);
  font-size: var(--font-size-sm);
  line-height: var(--line-height-normal);
}

.footnotes__title {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-md);
}

.footnotes__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.footnotes__item {
  display: flex;
  gap: var(--space-2);
  scroll-margin-top: calc(var(--space-16) + var(--space-4));
}

.footnotes__item:target {
  background: var(--color-surface-subtle);
}

.footnotes__number {
  flex: none;
  min-width: var(--space-5);
  color: var(--color-muted);
  font-variant-numeric: tabular-nums;
}

.footnotes__body {
  min-width: 0;
  overflow-wrap: anywhere;
}

.footnotes__text + .footnotes__source,
.footnotes__source + .footnotes__back,
.footnotes__text + .footnotes__back {
  margin-inline-start: var(--space-1);
}

.footnotes__back {
  text-decoration: none;
}
</style>
