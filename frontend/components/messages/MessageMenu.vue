<script setup lang="ts">
// The «…» of a message (E13-05, docs/ui/messages.md, ADR-0216): a dropdown menu (UiMenu) on a wide screen, a bottom sheet
// on a phone (narrower than 640 px), as a comment's menu. A long press on the message opens the same sheet: the dialog
// screen sets `sheet`. What the items do belongs to the screen (`select`), which is told once the sheet is gone, so the
// focus is back before a confirmation or a form takes it. The items are made when the menu opens: «Редактировать» has a term.
import { Ellipsis } from 'lucide-vue-next'
import { computed, nextTick, ref, watch } from 'vue'
import type { ChatMessage } from '../../api/messages'
import UiMenu from '../ui/UiMenu.vue'
import UiSheet from '../ui/UiSheet.vue'
import { phoneQuery, useMediaQuery } from '../../composables/useMediaQuery'
import { messageMenuItems, type MessageMenuAction } from '../../utils/message-menu'
import { t } from '../../i18n'

const props = defineProps<{ message: ChatMessage; own: boolean; time: string }>()
const emit = defineEmits<{ select: [action: MessageMenuAction] }>()
const sheet = defineModel<boolean>('sheet', { default: false })

const isPhone = useMediaQuery(phoneQuery)
const now = ref(Date.now())
const items = computed(() => messageMenuItems(props.message, props.own, now.value))
const label = computed(() => t('messages.actions.menu', { time: props.time }))

function look() {
  now.value = Date.now()
}
watch(sheet, (open) => open && look(), { flush: 'sync' })

async function choose(id: string) {
  sheet.value = false
  await nextTick()
  emit('select', id as MessageMenuAction)
}
</script>

<template>
  <div v-if="items.length > 0" class="message-menu" data-testid="message-menu">
    <template v-if="isPhone">
      <button
        type="button"
        class="message-menu__trigger"
        aria-haspopup="dialog"
        :aria-label="label"
        @click="sheet = true"
      >
        <Ellipsis class="message-menu__icon" aria-hidden="true" />
      </button>
      <UiSheet v-model:open="sheet" :title="t('messages.actions.title')">
        <ul class="message-menu__sheet" data-testid="message-menu-sheet">
          <li v-for="item in items" :key="item.id">
            <button
              type="button"
              class="message-menu__item"
              :class="{ 'message-menu__item--danger': item.danger }"
              :data-id="item.id"
              @click="choose(item.id)"
            >
              <component :is="item.icon" class="message-menu__icon" aria-hidden="true" />
              {{ item.label }}
            </button>
          </li>
        </ul>
      </UiSheet>
    </template>
    <UiMenu v-else :items="items" :label="label" :align="own ? 'end' : 'start'" @open="look" @select="choose">
      <template #trigger>
        <Ellipsis class="message-menu__icon" aria-hidden="true" />
      </template>
    </UiMenu>
  </div>
</template>

<style scoped>
/* The button's touch area reaches into the padding of the bubble, so the bubble stays low. */
.message-menu {
  margin: calc(-1 * var(--space-2)) calc(-1 * var(--space-2)) calc(-1 * var(--space-2)) auto;
}

.message-menu__trigger {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-muted);
  cursor: pointer;
}

.message-menu__trigger:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

.message-menu__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

.message-menu__sheet {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.message-menu__item {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  width: 100%;
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  text-align: start;
  cursor: pointer;
}

.message-menu__item:hover {
  background: var(--color-surface-subtle);
}

.message-menu__item--danger {
  color: var(--color-danger);
}
</style>
