<script setup lang="ts">
// «Горячие клавиши» of the editor (E05-25, ADR-0161): the markdown shortcuts and the key combinations, read from
// editor/shortcuts.ts, the list the handlers use too. The keys are named for the reader's platform: ⌘ ⌥ ⇧ on a Mac,
// Ctrl Alt Shift elsewhere; each combination is also given in words for a screen reader. A modal of the base UI
// (ADR-0013): a bottom sheet on a phone.
import { computed } from 'vue'
import UiModal from '../ui/UiModal.vue'
import {
  blockHotkeys,
  comboKeys,
  comboText,
  editorHotkeys,
  isApplePlatform,
  markdownHelp,
  type Hotkey,
} from '../../editor/shortcuts'
import { t } from '../../i18n'

const open = defineModel<boolean>('open', { default: false })

const mac = computed(() => open.value && isApplePlatform())

const groups = computed(() => [
  { title: t('editor.shortcutsBlocks'), items: blockHotkeys as Hotkey[], testid: 'shortcuts-blocks' },
  { title: t('editor.shortcutsEditing'), items: editorHotkeys, testid: 'shortcuts-editing' },
])

const finish = (key: 'space' | 'enter' | null) =>
  key === 'space' ? t('editor.keySpace') : key === 'enter' ? 'Enter' : null

/** The help of other components (the hint of a button) names the platform's keys too. */
const platformText = (text: string) =>
  mac.value ? text.replace(/Ctrl\+/g, '⌘').replace(/Alt\+/g, '⌥') : text
</script>

<template>
  <UiModal v-model:open="open" :title="t('editor.shortcuts')">
    <div class="editor-shortcuts" data-testid="editor-shortcuts" :data-platform="mac ? 'mac' : 'other'">
      <section class="editor-shortcuts__group" data-testid="shortcuts-markdown">
        <h3 class="editor-shortcuts__title">{{ t('editor.shortcutsMarkdown') }}</h3>
        <p class="editor-shortcuts__note">{{ platformText(t('editor.shortcutsNote')) }}</p>
        <dl class="editor-shortcuts__list">
          <div v-for="item in markdownHelp" :key="item.typed" class="editor-shortcuts__row">
            <dt class="editor-shortcuts__label">{{ item.label }}</dt>
            <dd class="editor-shortcuts__keys">
              <kbd class="editor-shortcuts__key editor-shortcuts__key--typed">{{ item.typed }}</kbd>
              <template v-if="finish(item.key)">
                <span class="editor-shortcuts__then">{{ t('editor.shortcutsThen') }}</span>
                <kbd class="editor-shortcuts__key">{{ finish(item.key) }}</kbd>
              </template>
              <span v-else class="editor-shortcuts__then">{{ t('editor.shortcutsClosing') }}</span>
            </dd>
          </div>
        </dl>
      </section>
      <section
        v-for="group in groups"
        :key="group.testid"
        class="editor-shortcuts__group"
        :data-testid="group.testid"
      >
        <h3 class="editor-shortcuts__title">{{ group.title }}</h3>
        <dl class="editor-shortcuts__list">
          <div v-for="item in group.items" :key="item.label" class="editor-shortcuts__row">
            <dt class="editor-shortcuts__label">{{ item.label }}</dt>
            <dd class="editor-shortcuts__keys" data-testid="shortcut-combo">
              <!-- The keys in words for a screen reader; a <dd> takes no aria-label. -->
              <span class="visually-hidden" data-testid="shortcut-words">{{
                comboText(item.combo, mac)
              }}</span>
              <kbd
                v-for="key in comboKeys(item.combo, mac)"
                :key="key"
                class="editor-shortcuts__key"
                aria-hidden="true"
                >{{ key }}</kbd
              >
            </dd>
          </div>
        </dl>
      </section>
    </div>
  </UiModal>
</template>

<style scoped>
.editor-shortcuts {
  display: flex;
  flex-direction: column;
  gap: var(--space-5);
}
.editor-shortcuts__title {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}
.editor-shortcuts__note {
  margin: 0 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
.editor-shortcuts__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
}
.editor-shortcuts__row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}
.editor-shortcuts__label {
  margin: 0;
}
.editor-shortcuts__keys {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-1);
  margin: 0;
}
.editor-shortcuts__key {
  min-width: var(--space-6);
  padding: 0 var(--space-2);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-sm);
  background: var(--color-surface-subtle);
  font-family: var(--font-family-mono);
  font-size: var(--font-size-sm);
  line-height: var(--line-height-normal);
  text-align: center;
}
.editor-shortcuts__then {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
