<script setup lang="ts">
// A code block of a post (E05-15, ADR-0145, docs/ui/post.md): the code as plain text in `pre > code`, drawn on the
// server and escaped by Vue, so the reader sees it at once with its indentation, spaces and tabs (tab size 4). A long
// line scrolls inside the block, never the page. Highlighting comes later and only on screen: when the block nears the
// viewport, utils/highlight.ts (highlight.js with the languages of the allow list) is imported and the same text is
// drawn again with token classes in the same font, so nothing moves. Without the highlighter (it failed to load, or
// `plain`) the text stays as it is. «Копировать» puts the code on the clipboard (Clipboard API).
// States on the figure: data-highlight `none` (plain, nothing to load), `pending` (waiting to be on screen), `loading`,
// `done` and `error` (the highlighter did not load; the code stays plain).
import { computed, onBeforeUnmount, onMounted, ref, useTemplateRef } from 'vue'
import { codeLanguageName, type CodeLanguage } from '../../utils/code-languages'
import { t } from '../../i18n'

const props = defineProps<{ code: string; language: CodeLanguage }>()

/** The language's name over the code; plain code is just «Код». */
const languageName = computed(() =>
  props.language === 'plain' ? t('post.code') : codeLanguageName(props.language),
)

type Highlight = 'none' | 'pending' | 'loading' | 'done' | 'error'
const highlight = ref<Highlight>(props.language === 'plain' ? 'none' : 'pending')
const html = ref<string | null>(null)
const copy = ref<'idle' | 'copied' | 'failed'>('idle')
const root = useTemplateRef<HTMLElement>('root')

let observer: IntersectionObserver | null = null
let copyTimer: ReturnType<typeof setTimeout> | undefined

async function load() {
  observer?.disconnect()
  observer = null
  if (highlight.value !== 'pending') return
  highlight.value = 'loading'
  try {
    const { highlightCode } = await import('../../utils/highlight')
    html.value = highlightCode(props.code, props.language)
    highlight.value = html.value === null ? 'none' : 'done'
  } catch {
    highlight.value = 'error'
  }
}

onMounted(() => {
  if (highlight.value !== 'pending' || !root.value) return
  if (typeof IntersectionObserver === 'undefined') {
    void load()
    return
  }
  observer = new IntersectionObserver(
    (entries) => {
      if (entries.some((entry) => entry.isIntersecting)) void load()
    },
    { rootMargin: '200px 0px' },
  )
  observer.observe(root.value)
})

onBeforeUnmount(() => {
  observer?.disconnect()
  clearTimeout(copyTimer)
})

async function copyCode() {
  clearTimeout(copyTimer)
  try {
    if (!navigator.clipboard) throw new Error('No clipboard')
    await navigator.clipboard.writeText(props.code)
    copy.value = 'copied'
  } catch {
    copy.value = 'failed'
  }
  copyTimer = setTimeout(() => (copy.value = 'idle'), 2000)
}
</script>

<!-- eslint-disable vue/no-v-html -- highlight.js escapes the code and adds only its span classes (ADR-0145) -->
<template>
  <figure
    ref="root"
    class="code-block"
    data-testid="post-block-code"
    :data-language="props.language"
    :data-highlight="highlight"
  >
    <figcaption class="code-block__bar">
      <span class="code-block__language" data-testid="code-language">{{ languageName }}</span>
      <span class="code-block__status" role="status" data-testid="code-copy-status">
        {{ copy === 'copied' ? t('post.codeCopied') : copy === 'failed' ? t('post.codeCopyFailed') : '' }}
      </span>
      <button type="button" class="code-block__copy" data-testid="code-copy" @click="copyCode">
        {{ t('post.codeCopy') }}
      </button>
    </figcaption>
    <pre
      class="code-block__pre"
      dir="ltr"
      tabindex="0"
      :aria-label="
        props.language === 'plain' ? t('post.code') : t('post.codeLabel', { language: languageName })
      "
    ><code v-if="html !== null" class="code-block__code" data-testid="code-text" v-html="html" /><code v-else class="code-block__code" data-testid="code-text">{{ props.code }}</code></pre>
  </figure>
</template>

<style scoped>
.code-block {
  margin: 0;
  min-width: 0;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  overflow: hidden;
}

.code-block__bar {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  padding-block: var(--space-1);
  padding-inline: var(--space-3) var(--space-1);
  border-block-end: var(--size-border) solid var(--color-border);
  font-size: var(--font-size-sm);
  line-height: var(--line-height-normal);
  color: var(--color-muted);
}

.code-block__language {
  font-weight: var(--font-weight-medium);
}

.code-block__status {
  margin-inline-start: auto;
}

.code-block__copy {
  min-height: var(--size-touch);
  padding-inline: var(--space-3);
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.code-block__copy:hover {
  background: var(--color-surface);
}

.code-block__copy:focus-visible,
.code-block__pre:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: calc(-1 * var(--size-focus-ring));
}

/* A long line scrolls inside the block (docs/ui/post.md); the text keeps its spaces and tabs. */
.code-block__pre {
  margin: 0;
  padding: var(--space-3);
  overflow-x: auto;
  font-family: var(--font-family-mono);
  font-size: var(--font-size-sm);
  line-height: var(--line-height-normal);
  white-space: pre;
  tab-size: 4;
  color: var(--color-text);
}

.code-block__code {
  font: inherit;
  white-space: inherit;
}

/* The highlight.js classes on the site's colour tokens (ADR-0012), the same in both themes' terms; only colour and
   italics, so the highlighted text keeps the metrics of the plain one. */
.code-block__code :deep(.hljs-comment),
.code-block__code :deep(.hljs-quote),
.code-block__code :deep(.hljs-meta) {
  color: var(--color-muted);
  font-style: italic;
}

.code-block__code :deep(.hljs-keyword),
.code-block__code :deep(.hljs-selector-tag),
.code-block__code :deep(.hljs-built_in),
.code-block__code :deep(.hljs-tag),
.code-block__code :deep(.hljs-name) {
  color: var(--color-accent);
}

.code-block__code :deep(.hljs-string),
.code-block__code :deep(.hljs-regexp),
.code-block__code :deep(.hljs-addition),
.code-block__code :deep(.hljs-symbol) {
  color: var(--color-success);
}

.code-block__code :deep(.hljs-number),
.code-block__code :deep(.hljs-literal),
.code-block__code :deep(.hljs-attr),
.code-block__code :deep(.hljs-attribute),
.code-block__code :deep(.hljs-variable),
.code-block__code :deep(.hljs-template-variable) {
  color: var(--color-warning);
}

.code-block__code :deep(.hljs-title),
.code-block__code :deep(.hljs-type),
.code-block__code :deep(.hljs-section),
.code-block__code :deep(.hljs-deletion) {
  color: var(--color-danger);
}
</style>
