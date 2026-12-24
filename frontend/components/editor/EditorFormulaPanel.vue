<script setup lang="ts">
// The field of a formula in the line of a text (E05-26b, ADR-0151, docs/ui/editor.md): it opens under the formula when
// the author makes one from the floating panel or presses one, with the LaTeX source, its drawing 250 ms after the last
// key and KaTeX's message for a source in error. Enter, «Готово» or a press outside keeps the source, an empty one
// removes the formula, Esc leaves the formula as it was. The caret then goes on after the formula.
import { nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { useToast } from '../../composables/useToast'
import { formulaPreviewDelay } from '../../editor/formula'
import {
  bffDrawFormulas,
  fitsFormulas,
  formulaEditEvent,
  formulaSource,
  type DrawFormulas,
} from '../../editor/inline-formula'
import {
  inlineFormulaMaxLength,
  inlineFormulasMaxCount,
  inlineFormulasMaxTotal,
  normalizeFormula,
} from '../../utils/formula'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** The editor's holder: the formulas inside it are edited. */
    holder?: HTMLElement
    draw?: DrawFormulas
  }>(),
  { holder: undefined, draw: bffDrawFormulas },
)

const emit = defineEmits<{
  /** The field opened: what the formula is now is a step of the history of its own. */
  open: []
}>()

const toast = useToast()
const element = ref<HTMLElement | null>(null)
const latex = ref('')
const html = ref('')
const error = ref('')
const position = ref({ top: '0px', left: '0px' })
const panel = ref<HTMLElement>()
const input = ref<HTMLInputElement>()

let timer: ReturnType<typeof setTimeout> | undefined
/** The drawing of the latest source: an older one finishing late is dropped. */
let drawing = 0

async function open(event: Event) {
  if (!(event.target instanceof HTMLElement)) return
  if (element.value && element.value !== event.target) finish(true, false)
  element.value = event.target
  latex.value = formulaSource(event.target)
  html.value = ''
  error.value = ''
  emit('open')
  void preview()
  await nextTick()
  place()
  input.value?.focus()
  input.value?.select()
}

/** Under the formula, inside the editor's width; the panel moves with the text when the editor scrolls. */
function place() {
  const parent = panel.value?.offsetParent
  if (!element.value || !panel.value || !parent) return
  const at = element.value.getBoundingClientRect()
  const around = parent.getBoundingClientRect()
  const left = Math.max(0, Math.min(at.left - around.left, around.width - panel.value.offsetWidth))
  position.value = { top: `${Math.round(at.bottom - around.top) + 4}px`, left: `${Math.round(left)}px` }
  void nextTick(() => panel.value?.scrollIntoView?.({ block: 'nearest' }))
}

function schedule() {
  clearTimeout(timer)
  timer = setTimeout(() => void preview(), formulaPreviewDelay)
}

async function preview() {
  const id = ++drawing
  const source = normalizeFormula(latex.value)
  if (!source) {
    html.value = ''
    error.value = ''
    return
  }
  const result = await props.draw([source]).then(
    ([drawn]) => drawn,
    () => undefined,
  )
  if (id !== drawing) return
  if (result && 'html' in result) {
    html.value = result.html
    error.value = ''
  } else {
    // The last good drawing stays, faded, so a half-typed formula does not make the panel jump.
    error.value = result
      ? t('editor.formulaError', { message: result.error })
      : t('editor.formulaPreviewFailed')
  }
}

/** Closes the panel: with `keep` the typed source goes into the formula; `focus` puts the caret after it. */
function finish(keep: boolean, focus = true) {
  const formula = element.value
  if (!formula) return
  clearTimeout(timer)
  drawing++
  element.value = null
  // Undo or a removed block may have taken the formula away meanwhile.
  if (!formula.isConnected) return
  let source = keep ? normalizeFormula(latex.value) : formulaSource(formula)
  if (source && props.holder && !fitsFormulas(props.holder, formula, source)) {
    toast.show(
      t('editor.inlineFormulaLimit', { count: inlineFormulasMaxCount, total: inlineFormulasMaxTotal }),
      { tone: 'error' },
    )
    // A formula that fitted keeps its old source; a new one over the limit goes back to being text.
    source = formulaSource(formula)
    if (!fitsFormulas(props.holder, formula, source)) {
      formula.replaceWith(source)
      return
    }
  }
  const editable = formula.parentElement?.closest<HTMLElement>('[contenteditable="true"]')
  const caret = document.createRange()
  if (source) {
    if (source !== formulaSource(formula)) formula.textContent = source
    // After the no-break space the tool puts behind a formula at the end of the text, so the next word is apart.
    const next = formula.nextSibling
    if (next instanceof Text && next.data === '\u00a0') caret.setStart(next, 1)
    else caret.setStartAfter(formula)
  } else {
    caret.setStartBefore(formula)
    formula.remove()
  }
  caret.collapse(true)
  if (!focus || !editable) return
  editable.focus({ preventScroll: true })
  const selection = window.getSelection()
  selection?.removeAllRanges()
  selection?.addRange(caret)
}

function onKeydown(event: KeyboardEvent) {
  // The editor's window closes on Esc and Editor.js reads keys on the document: these are the panel's.
  event.stopPropagation()
  if (event.isComposing) return
  if (event.key === 'Enter' && event.target === input.value) {
    event.preventDefault()
    finish(true)
  } else if (event.key === 'Escape') {
    event.preventDefault()
    finish(false)
  }
}

function onPressOutside(event: Event) {
  if (!element.value || !(event.target instanceof Node)) return
  if (panel.value?.contains(event.target) || element.value.contains(event.target)) return
  finish(true, false)
}

watch(
  () => props.holder,
  (holder, before) => {
    before?.removeEventListener(formulaEditEvent, open)
    holder?.addEventListener(formulaEditEvent, open)
  },
  { immediate: true },
)

watch(element, (now) => {
  if (now) document.addEventListener('pointerdown', onPressOutside, true)
  else document.removeEventListener('pointerdown', onPressOutside, true)
})

onBeforeUnmount(() => {
  props.holder?.removeEventListener(formulaEditEvent, open)
  document.removeEventListener('pointerdown', onPressOutside, true)
  clearTimeout(timer)
  drawing++
})
</script>

<!-- eslint-disable vue/no-v-html -- KaTeX's MathML drawn by the site's server with trust off (ADR-0151) -->
<template>
  <div
    v-if="element"
    ref="panel"
    class="formula-panel"
    role="dialog"
    :aria-label="t('editor.inlineFormula')"
    :style="position"
    data-testid="formula-panel"
    @keydown="onKeydown"
  >
    <div class="formula-panel__row">
      <input
        ref="input"
        v-model="latex"
        class="formula-panel__input"
        type="text"
        dir="ltr"
        :maxlength="inlineFormulaMaxLength"
        :placeholder="t('editor.formulaPlaceholder')"
        :aria-label="t('editor.formulaField')"
        :aria-invalid="error !== ''"
        aria-describedby="formula-panel-error"
        autocapitalize="off"
        autocomplete="off"
        autocorrect="off"
        spellcheck="false"
        enterkeyhint="done"
        data-testid="formula-panel-input"
        @input="schedule"
        @paste.stop
      />
      <button
        type="button"
        class="formula-panel__done"
        data-testid="formula-panel-done"
        @click="finish(true)"
      >
        {{ t('editor.inlineFormulaDone') }}
      </button>
    </div>
    <div
      v-if="html"
      class="formula-panel__preview"
      :class="{ 'formula-panel__preview--stale': error }"
      dir="ltr"
      role="img"
      :aria-label="t('editor.formulaPreview')"
      data-testid="formula-panel-preview"
      v-html="html"
    />
    <p id="formula-panel-error" class="formula-panel__error" role="status" data-testid="formula-panel-error">
      {{ error }}
    </p>
  </div>
</template>

<style scoped>
.formula-panel {
  position: absolute;
  z-index: 5;
  box-sizing: border-box;
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  width: var(--size-aside);
  max-width: 100%;
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  box-shadow: 0 var(--space-2) var(--space-6) var(--color-shadow);
  font-family: var(--font-family-sans);
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
}

.formula-panel__row {
  display: flex;
  gap: var(--space-2);
}

.formula-panel__input {
  box-sizing: border-box;
  flex: 1;
  min-width: 0;
  min-height: var(--size-touch);
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font-family: var(--font-family-mono);
  /* Not smaller than the body text: a phone zooms into a smaller field on focus. */
  font-size: var(--font-size-md);
}

.formula-panel__input[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.formula-panel__done {
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: 0;
  border-radius: var(--radius-sm);
  background: var(--color-surface-subtle);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.formula-panel__preview {
  overflow-x: auto;
  font-size: var(--font-size-lg);
}

.formula-panel__preview--stale {
  opacity: 0.5;
}

.formula-panel__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.formula-panel__error:empty {
  display: none;
}
</style>
