<script setup lang="ts">
// The preview of the post being written (E05-23, FR-EDITOR, ADR-0149, docs/ui/editor.md): a window over the editor
// that frames the preview page of the saved draft (pages/write-preview.vue), drawn by the post page's own components.
// «Компьютер / Телефон» is a group of radio buttons (arrows move between them): the computer's view takes the window's
// width, the phone's is a frame 390 px wide, so the page inside lays itself out by its own media queries, as on a phone.
// On a real phone there is nothing to choose: the preview takes the screen's width. A new revision loads the frame anew.
import { computed, ref, useId, watch } from 'vue'
import UiModal from '../ui/UiModal.vue'
import { postPreviewPath } from '../../utils/post-preview'
import { t } from '../../i18n'

const props = defineProps<{
  /** The saved draft the preview shows. */
  draftId: string
  /** Its revision on the server: the frame is loaded again once it changes. */
  revision: number | null
}>()

const open = defineModel<boolean>('open', { default: false })

type PreviewView = 'desktop' | 'phone'
const view = ref<PreviewView>('desktop')
const views: { id: PreviewView; label: string }[] = [
  { id: 'desktop', label: t('editor.previewDesktop') },
  { id: 'phone', label: t('editor.previewPhone') },
]
const name = useId()

const src = computed(() => `${postPreviewPath(props.draftId)}?v=${props.revision ?? 0}`)
const loaded = ref(false)
watch([open, src], () => {
  loaded.value = false
})
</script>

<template>
  <UiModal v-model:open="open" :title="t('editor.preview')" presentation="sheet" fullscreen>
    <div class="post-preview" :data-view="view" data-testid="post-preview">
      <fieldset class="post-preview__views">
        <legend class="visually-hidden">{{ t('editor.previewView') }}</legend>
        <label v-for="option in views" :key="option.id" class="post-preview__view">
          <input
            v-model="view"
            type="radio"
            class="post-preview__radio"
            :name="name"
            :value="option.id"
            :data-autofocus="option.id === view ? '' : undefined"
            :data-testid="`preview-view-${option.id}`"
          />
          <span>{{ option.label }}</span>
        </label>
      </fieldset>
      <div class="post-preview__stage" :aria-busy="!loaded">
        <p v-if="!loaded" class="visually-hidden" role="status">{{ t('editor.previewLoading') }}</p>
        <iframe
          :key="src"
          :src="src"
          :title="t('editor.previewFrame')"
          class="post-preview__frame"
          data-testid="preview-frame"
          @load="loaded = true"
        />
      </div>
    </div>
  </UiModal>
</template>

<style scoped>
.post-preview {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  /* The window's header and gaps take the rest of the screen. */
  block-size: calc(100dvh - 2 * var(--space-12));
}

.post-preview__views {
  display: inline-flex;
  align-self: center;
  margin: 0;
  padding: var(--space-1);
  border: 0;
  border-radius: var(--radius-full);
  background: var(--color-surface-subtle);
}

.post-preview__view {
  position: relative;
  padding: var(--space-1) var(--space-4);
  border-radius: var(--radius-full);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  cursor: pointer;
}

.post-preview__view:has(:checked) {
  background: var(--color-surface);
  color: var(--color-text);
  box-shadow: 0 0 0 var(--size-border) var(--color-border);
}

.post-preview__view:has(:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.post-preview__radio {
  position: absolute;
  inset: 0;
  margin: 0;
  opacity: 0;
  cursor: pointer;
}

.post-preview__stage {
  display: flex;
  flex: 1;
  justify-content: center;
  min-block-size: 0;
  border-radius: var(--radius-lg);
  background: var(--color-background);
}

.post-preview__frame {
  inline-size: 100%;
  block-size: 100%;
  border: 0;
  border-radius: var(--radius-lg);
}

.post-preview[data-view='phone'] .post-preview__frame {
  /* The phone of docs/spec.md section 5 and of the e2e `mobile` profile. */
  inline-size: 390px;
  max-inline-size: 100%;
  box-shadow: 0 0 0 var(--size-border) var(--color-border-strong);
}

/* On a phone the preview is the phone's own: nothing to choose, the frame takes the screen's width. */
@media (max-width: 639px) {
  .post-preview__views {
    display: none;
  }

  .post-preview[data-view='phone'] .post-preview__frame {
    inline-size: 100%;
    box-shadow: none;
  }
}
</style>
