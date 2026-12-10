<script setup lang="ts">
// The «…» menu of a comment (E09-05, docs/ui/comments.md, ADR-0059): its items come from utils/comment-menu.ts. A
// dropdown menu (UiMenu) on a wide screen, a bottom sheet on a phone (narrower than 640 px), as the post's menu.
// «Удалить» asks first in a dialog; `remove` deletes, and the dialog stays open with a toast when it fails.
// «Редактировать» is passed on (`edit`): the comment opens its text in a form. «Заблокировать автора» (E11-06,
// ADR-0091) asks first in BlockDialog and says once the author is blocked (`blocked`). «Скопировать ссылку» (E09-07,
// ADR-0107) copies the comment's permanent link (`link`) and says so in a toast. «В закладки» (E10-07) is passed on
// (`bookmark`), and so are the post author's «Закрепить» / «Открепить» (`pin`, E09-12, ADR-0167). The post author's
// «Удалить ветку» (E09-13, ADR-0184) asks first in its own dialog; `removeThread` deletes the comment with its replies. A moderator's
// «Удалить как модератор» and «Скрыть ветку» (E15-04b, ADR-0225) are passed on (`moderate`): the page asks for a reason;
// so is «Удалить по запросу автора» of a guest comment (E19-18, ADR-0256), for which it asks where the request came from.
// A long tree draws hundreds of these at once (#449), so a closed menu is only its button: the sheet and each dialog are
// made the first time they open and stay from then on, and the tree tells whether the screen is a phone's (`phone`).
import { Ellipsis } from 'lucide-vue-next'
import { computed, nextTick, reactive, ref, watchSyncEffect } from 'vue'
import type { BookmarkState } from '../../api/bookmarks'
import BlockDialog from '../blocks/BlockDialog.vue'
import UiButton from '../ui/UiButton.vue'
import UiMenu from '../ui/UiMenu.vue'
import UiModal from '../ui/UiModal.vue'
import UiSheet from '../ui/UiSheet.vue'
import { useToast } from '../../composables/useToast'
import type { CommentModerationKind } from '../../api/comment-moderation'
import {
  bookmarkItem,
  copyCommentLink,
  type CommentMenuAction,
  type CommentMenuItem,
} from '../../utils/comment-menu'
import { t } from '../../i18n'

const props = defineProps<{
  items: CommentMenuItem[]
  /** Deletes the comment; `false` when it failed. */
  remove: () => Promise<boolean>
  /** Deletes the comment with every reply under it, for the post's author; `false` when it failed. */
  removeThread?: () => Promise<boolean>
  /** The author «Заблокировать автора» blocks: the account and its blog's title. */
  author?: { accountId: string; name: string } | null
  /** The comment's permanent link «Скопировать ссылку» copies. */
  link?: string | null
  /**
   * The comment's bookmark state (E10-07, ADR-0113), read only once the menu opens: until then the «bookmark» item
   * of `items` is a placeholder, so a closed menu does no bookmark work.
   */
  bookmark?: (() => BookmarkState) | null
  /** The screen is a phone's: the items open in a bottom sheet. */
  phone?: boolean
}>()

// Opened once: from then on the item follows the comment's state.
const opened = ref(false)
const shown = computed(() => {
  const bookmark = props.bookmark
  if (!opened.value || !bookmark) return props.items
  return props.items.map((item) => (item.id === 'bookmark' ? bookmarkItem(bookmark()) : item))
})

const emit = defineEmits<{
  edit: []
  blocked: []
  bookmark: []
  pin: [pinned: boolean]
  moderate: [kind: CommentModerationKind]
}>()

const label = t('comments.menu')
const toast = useToast()
const sheetOpen = ref(false)
const confirmOpen = ref(false)
const blockOpen = ref(false)
const deleting = ref(false)
const threadOpen = ref(false)
// Opened once: the dialog stays made after it closes, as it gives the focus back.
const made = reactive({ sheet: false, confirm: false, block: false, thread: false })
watchSyncEffect(() => {
  if (sheetOpen.value) made.sheet = true
  if (confirmOpen.value) made.confirm = true
  if (blockOpen.value) made.block = true
  if (threadOpen.value) made.thread = true
})

function openSheet() {
  opened.value = true
  sheetOpen.value = true
}

// The confirmation opens only once the sheet is gone, so one dialog closes (and gives focus back) before the next.
async function choose(id: string) {
  const action = id as CommentMenuAction
  sheetOpen.value = false
  await nextTick()
  if (action === 'copy-link') {
    if (props.link) void copyCommentLink(props.link, toast)
  } else if (action === 'bookmark') emit('bookmark')
  else if (action === 'pin' || action === 'unpin') emit('pin', action === 'pin')
  else if (action === 'delete') confirmOpen.value = true
  else if (action === 'delete-thread') threadOpen.value = true
  else if (action === 'block') blockOpen.value = true
  else if (action === 'moderate-delete') emit('moderate', 'comment_deletion')
  else if (action === 'moderate-hide') emit('moderate', 'comment_thread_hiding')
  else if (action === 'moderate-erase') emit('moderate', 'guest_erasure')
  else emit('edit')
}

async function confirmDelete() {
  if (deleting.value) return
  deleting.value = true
  try {
    if (await props.remove()) {
      confirmOpen.value = false
      toast.show(t('comments.deleted'))
    } else toast.show(t('comments.deleteFailed'), { tone: 'error' })
  } finally {
    deleting.value = false
  }
}

async function confirmThread() {
  if (deleting.value || !props.removeThread) return
  deleting.value = true
  try {
    if (await props.removeThread()) {
      threadOpen.value = false
      toast.show(t('comments.threadDeleted'), { tone: 'success' })
    } else toast.show(t('comments.deleteThreadFailed'), { tone: 'error' })
  } finally {
    deleting.value = false
  }
}
</script>

<template>
  <div class="comment-menu" data-testid="comment-menu">
    <template v-if="phone">
      <button
        type="button"
        class="comment-menu__trigger"
        aria-haspopup="dialog"
        :aria-label="label"
        @click="openSheet"
      >
        <Ellipsis class="comment-menu__icon" aria-hidden="true" />
      </button>
      <UiSheet v-if="made.sheet" v-model:open="sheetOpen" :title="label">
        <ul class="comment-menu__sheet" data-testid="comment-menu-sheet">
          <li v-for="item in shown" :key="item.id">
            <button
              type="button"
              class="comment-menu__sheet-item"
              :class="{ 'comment-menu__sheet-item--danger': item.danger }"
              :data-id="item.id"
              @click="choose(item.id)"
            >
              <component :is="item.icon" class="comment-menu__icon" aria-hidden="true" />
              {{ item.label }}
            </button>
          </li>
        </ul>
      </UiSheet>
    </template>
    <UiMenu v-else :items="shown" :label="label" align="end" @open="opened = true" @select="choose">
      <template #trigger>
        <Ellipsis class="comment-menu__icon" aria-hidden="true" />
      </template>
    </UiMenu>

    <UiModal v-if="made.confirm" v-model:open="confirmOpen" :title="t('comments.deleteConfirm')">
      <p class="comment-menu__text">
        {{ t('comments.deleteConfirmText') }}
      </p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="confirmOpen = false">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton
          variant="danger"
          :loading="deleting"
          data-testid="comment-delete-confirm"
          @click="confirmDelete"
        >
          {{ t('actions.delete') }}
        </UiButton>
      </template>
    </UiModal>
    <UiModal v-if="made.thread" v-model:open="threadOpen" :title="t('comments.deleteThreadConfirm')">
      <p class="comment-menu__text">
        {{ t('comments.deleteThreadConfirmText') }}
      </p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="threadOpen = false">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton
          variant="danger"
          :loading="deleting"
          data-testid="comment-thread-delete-confirm"
          @click="confirmThread"
        >
          {{ t('comments.deleteThread') }}
        </UiButton>
      </template>
    </UiModal>
    <BlockDialog
      v-if="author && made.block"
      v-model:open="blockOpen"
      :account-id="author.accountId"
      :name="author.name"
      @blocked="emit('blocked')"
    />
  </div>
</template>

<style scoped>
.comment-menu {
  margin-left: auto;
}

.comment-menu__trigger {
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

.comment-menu__trigger:hover {
  background: var(--color-surface-subtle);
  color: var(--color-text);
}

.comment-menu__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

.comment-menu__sheet {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.comment-menu__sheet-item {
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

.comment-menu__sheet-item:hover {
  background: var(--color-surface-subtle);
}

.comment-menu__sheet-item--danger {
  color: var(--color-danger);
}

.comment-menu__text {
  margin: 0;
}
</style>
