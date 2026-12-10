<script setup lang="ts">
// The «…» menu of the post page (E07-05, FR-POST, docs/ui/post.md, ADR-0053): the author's items for their own post
// (edit, delete), a reader's for anyone else's (report, hide, copy the link) — utils/post-menu.ts decides which, and
// keeps the items whose feature is not built yet behind their flags. A dropdown menu (UiMenu) on a wide screen, a
// bottom sheet on a phone (narrower than 640 px). Deleting asks first in a dialog; `remove` deletes, and the dialog
// stays open with a toast when it fails. The flagged items are only passed on (`action`) to the tasks that build them.
// «Заблокировать автора» (E11-06, ADR-0091), for a signed-in reader with the author known, asks first in BlockDialog.
// «Скрыть» (E11-07, ADR-0119), for a signed-in reader of a published post, hides it from their feeds with a toast.
// «Закрепить в блоге» and «Открепить» (E04-07, ADR-0126), for the author's published post in their blog, call `pin`.
// «Снять с публикации» (E07-08, ADR-0155), for the author's published post, asks first in a dialog and calls `unpublish`.
// «История версий» (E07-09, ADR-0156), for the author's post published once, is passed on (`action`) to the page;
// so is «Редактировать» (E07-16, ADR-0157) when `edit` offers it: the page opens the post in the editor.
// «Соавтор» (E07-13, ADR-0232), for the author and the co-author, is passed on too; so is «Статистика» (E16-19, ADR-0251).
// «Закрепить в теме», «Открепить в теме» and «Убрать из темы» (E11-09, ADR-0186), for the owner and the moderators of
// the post's topic (`topicPinState`), call `topicPin`; removing asks for a reason first in TopicRemoveDialog.
// «Отписаться от треда» (E12-08, ADR-0214), for a signed-in reader of a published post: the menu asks whether the thread is
// muted as it opens and offers the other one; until the answer it offers to unsubscribe, which may be repeated.
import { Ellipsis } from 'lucide-vue-next'
import { computed, nextTick, ref } from 'vue'
import BlockDialog from '../blocks/BlockDialog.vue'
import TopicRemoveDialog from './TopicRemoveDialog.vue'
import UiButton from '../ui/UiButton.vue'
import UiMenu from '../ui/UiMenu.vue'
import UiModal from '../ui/UiModal.vue'
import UiSheet from '../ui/UiSheet.vue'
import { phoneQuery, useMediaQuery } from '../../composables/useMediaQuery'
import { useToast } from '../../composables/useToast'
import { hiddenApi, type HiddenApi } from '../../api/hidden'
import { mutedOf, mutedThreadsApi, type MutedThreadsApi } from '../../api/muted-threads'
import type { SanctionReason } from '../../api/topic-moderation'
import {
  copyPostLink,
  noPostMenuFeatures,
  postMenuItems,
  type PostMenuAction,
  type PostMenuFeatures,
  type PostPinState,
} from '../../utils/post-menu'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    own: boolean
    path: string
    features?: PostMenuFeatures
    /** Deletes the post; `true` once it is deleted (the page then leaves), `false` when it failed. */
    remove?: () => Promise<boolean>
    /** The author a signed-in reader may block: the account and its blog's title; `null` offers no blocking. */
    author?: { accountId: string; name: string } | null
    /** The published post a signed-in reader may hide from their feeds (E11-07); `null` offers no hiding. */
    hidePostId?: string | null
    /** The calls that hide the post; the site's server makes them (api/hidden.ts). */
    hidden?: HiddenApi
    /** The published post whose comments a signed-in reader may unsubscribe from (E12-08); `null` offers no item. */
    threadPostId?: string | null
    /** The calls that turn the thread's notifications off and on (api/muted-threads.ts). */
    threads?: MutedThreadsApi
    /** Whether the author's post may be pinned in their blog (E04-07); `null` offers no pinning. */
    pinState?: PostPinState
    /** Pins the post (`true`) or takes the pin off (`false`); `true` once done, `false` when it failed. */
    pin?: (pinned: boolean) => Promise<boolean>
    /** Takes the author's published post off; `true` once done, `false` when it failed. Missing offers no item. */
    unpublish?: () => Promise<boolean>
    /** Offers «История версий» (E07-09, ADR-0156): passed on as the `history` action. */
    history?: boolean
    /** Offers «Редактировать» (E07-16, ADR-0157): passed on as the `edit` action. */
    edit?: boolean
    /** Offers «Соавтор» (E07-13, ADR-0232): passed on as the `co-author` action. */
    coAuthor?: boolean
    /** Offers «Статистика» (E16-19, ADR-0251): passed on as the `stats` action. */
    stats?: boolean
    /** Offers «Анонсировать в Telegram» (E19-19, ADR-0257): passed on as the `announce` action. */
    announce?: boolean
    /** Offers «Ответить постом» (E07-10, ADR-0163): passed on as the `reply` action. */
    reply?: boolean
    /** Whether the reader runs the post's topic and it is pinned there (E11-09); `null` offers no topic tools. */
    topicPinState?: PostPinState
    /** Pins the post at the top of its topic (`true`) or takes the pin off; `true` once done. */
    topicPin?: (pinned: boolean) => Promise<boolean>
    /** Removes the post from its topic with a reason; `true` once done. */
    topicRemove?: (reason: string, note: string | null) => Promise<boolean>
    /** The reasons a moderator gives; `null` when they could not be read. */
    loadReasons?: () => Promise<SanctionReason[] | null>
  }>(),
  {
    features: () => noPostMenuFeatures,
    remove: undefined,
    author: null,
    hidePostId: null,
    hidden: undefined,
    threadPostId: null,
    threads: undefined,
    pinState: null,
    pin: undefined,
    unpublish: undefined,
    topicPinState: null,
    topicPin: undefined,
    topicRemove: undefined,
    loadReasons: async () => null,
  },
)

const emit = defineEmits<{
  action: [
    action: Exclude<
      PostMenuAction,
      | 'delete'
      | 'copy-link'
      | 'block'
      | 'hide'
      | 'mute-thread'
      | 'unmute-thread'
      | 'pin'
      | 'unpin'
      | 'unpublish'
      | 'topic-pin'
      | 'topic-unpin'
      | 'topic-remove'
    >,
  ]
}>()

const label = t('post.menu')
const toast = useToast()
const isPhone = useMediaQuery(phoneQuery)
const threadMuted = ref(false)
const items = computed(() =>
  postMenuItems(
    props.own,
    props.features,
    props.author !== null,
    props.hidePostId !== null,
    props.pinState,
    props.unpublish !== undefined,
    props.history,
    props.edit,
    props.reply,
    props.topicPin && props.topicRemove ? props.topicPinState : null,
    props.threadPostId === null ? null : threadMuted.value,
    props.coAuthor,
    props.stats,
    props.announce,
  ),
)

const threads = () => props.threads ?? mutedThreadsApi()
async function readThread() {
  if (props.threadPostId)
    threadMuted.value = mutedOf(await threads().state(props.threadPostId)) ?? threadMuted.value
}
async function setThread(muted: boolean) {
  if (!props.threadPostId) return
  const result = await (muted ? threads().mute(props.threadPostId) : threads().unmute(props.threadPostId))
  if (mutedOf(result) === null) {
    toast.show(result.status === 401 ? t('settings.sessionEnded') : t('notifications.threadFailed'), {
      tone: 'error',
    })
    return
  }
  threadMuted.value = muted
  toast.show(t(muted ? 'notifications.threadMuted' : 'notifications.threadUnmuted'), { tone: 'success' })
}
function openSheet() {
  sheetOpen.value = true
  void readThread()
}

// «Скрыть» (E11-07, ADR-0119): the post leaves the reader's feeds; the page stays, and the settings bring it back.
async function hide() {
  if (!props.hidePostId) return
  const result = await (props.hidden ?? hiddenApi()).hide('posts', props.hidePostId)
  if (result.status === 204) toast.show(t('hidden.postHidden'), { tone: 'success' })
  else
    toast.show(result.status === 401 ? t('settings.sessionEnded') : t('hidden.hideFailed'), { tone: 'error' })
}
// «Закрепить в блоге» (E04-07, ADR-0126): the page pins the post or takes the pin off and reads it again.
async function togglePin(pinned: boolean) {
  if (!props.pin) return
  if (await props.pin(pinned))
    toast.show(pinned ? t('post.pinDone') : t('post.unpinDone'), { tone: 'success' })
  else toast.show(pinned ? t('post.pinFailed') : t('post.unpinFailed'), { tone: 'error' })
}
// «Закрепить в теме» (E11-09, ADR-0186): the page pins the post at the top of its topic or takes the pin off.
async function toggleTopicPin(pinned: boolean) {
  if (!props.topicPin) return
  if (await props.topicPin(pinned))
    toast.show(pinned ? t('post.topicPinDone') : t('post.topicUnpinDone'), { tone: 'success' })
  else toast.show(t('post.topicActionFailed'), { tone: 'error' })
}
async function removeFromTopic(reason: string, note: string | null): Promise<boolean> {
  return props.topicRemove ? props.topicRemove(reason, note) : false
}
const sheetOpen = ref(false)
const topicRemoveOpen = ref(false)
const confirmOpen = ref(false)
const blockOpen = ref(false)
const deleting = ref(false)
const unpublishOpen = ref(false)
const unpublishing = ref(false)

// The link is copied at once, while the tap still counts as the person's gesture; the confirmation opens only once the
// sheet is gone, so one dialog closes (and gives focus back) before the next one takes it.
async function choose(id: string) {
  const action = id as PostMenuAction
  if (action === 'copy-link') void copyPostLink(props.path, toast)
  sheetOpen.value = false
  await nextTick()
  if (action === 'delete') confirmOpen.value = true
  else if (action === 'unpublish') unpublishOpen.value = true
  else if (action === 'block') blockOpen.value = true
  else if (action === 'hide') await hide()
  else if (action === 'mute-thread' || action === 'unmute-thread') await setThread(action === 'mute-thread')
  else if (action === 'pin' || action === 'unpin') await togglePin(action === 'pin')
  else if (action === 'topic-pin' || action === 'topic-unpin') await toggleTopicPin(action === 'topic-pin')
  else if (action === 'topic-remove') topicRemoveOpen.value = true
  else if (action !== 'copy-link') emit('action', action)
}

async function confirmDelete() {
  if (!props.remove || deleting.value) return
  deleting.value = true
  try {
    if (await props.remove()) confirmOpen.value = false
    else toast.show(t('post.deleteFailed'), { tone: 'error' })
  } finally {
    deleting.value = false
  }
}

// «Снять с публикации» (E07-08, ADR-0155): the page takes the post off and shows it as the author's draft again.
async function confirmUnpublish() {
  if (!props.unpublish || unpublishing.value) return
  unpublishing.value = true
  try {
    if (await props.unpublish()) {
      unpublishOpen.value = false
      toast.show(t('post.unpublishDone'), { tone: 'success' })
    } else toast.show(t('post.unpublishFailed'), { tone: 'error' })
  } finally {
    unpublishing.value = false
  }
}
</script>

<template>
  <div class="post-menu" data-testid="post-menu">
    <template v-if="isPhone">
      <button
        type="button"
        class="post-menu__trigger"
        aria-haspopup="dialog"
        :aria-label="label"
        @click="openSheet"
      >
        <Ellipsis class="post-menu__icon" aria-hidden="true" />
      </button>
      <UiSheet v-model:open="sheetOpen" :title="label">
        <ul class="post-menu__sheet" data-testid="post-menu-sheet">
          <li v-for="item in items" :key="item.id">
            <button
              type="button"
              class="post-menu__sheet-item"
              :class="{ 'post-menu__sheet-item--danger': item.danger }"
              :data-id="item.id"
              @click="choose(item.id)"
            >
              <component :is="item.icon" class="post-menu__icon" aria-hidden="true" />
              {{ item.label }}
            </button>
          </li>
        </ul>
      </UiSheet>
    </template>
    <UiMenu v-else :items="items" :label="label" align="end" @open="readThread" @select="choose">
      <template #trigger>
        <Ellipsis class="post-menu__icon" aria-hidden="true" />
      </template>
    </UiMenu>

    <UiModal v-model:open="confirmOpen" :title="t('post.deleteConfirm')">
      <p class="post-menu__text">{{ t('post.deleteConfirmText') }}</p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="confirmOpen = false">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton
          variant="danger"
          :loading="deleting"
          data-testid="post-delete-confirm"
          @click="confirmDelete"
        >
          {{ t('actions.delete') }}
        </UiButton>
      </template>
    </UiModal>
    <UiModal v-model:open="unpublishOpen" :title="t('post.unpublishConfirm')">
      <p class="post-menu__text">{{ t('post.unpublishConfirmText') }}</p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="unpublishOpen = false">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton :loading="unpublishing" data-testid="post-unpublish-confirm" @click="confirmUnpublish">
          {{ t('post.unpublish') }}
        </UiButton>
      </template>
    </UiModal>
    <TopicRemoveDialog
      v-if="topicRemove"
      v-model:open="topicRemoveOpen"
      :load-reasons="loadReasons"
      :remove="removeFromTopic"
    />
    <BlockDialog v-if="author" v-model:open="blockOpen" :account-id="author.accountId" :name="author.name" />
  </div>
</template>

<style scoped>
.post-menu {
  margin-left: auto;
}

.post-menu__trigger {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-text);
  cursor: pointer;
}

.post-menu__trigger:hover {
  background: var(--color-surface-subtle);
}

.post-menu__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

.post-menu__sheet {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.post-menu__sheet-item {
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

.post-menu__sheet-item:hover {
  background: var(--color-surface-subtle);
}

.post-menu__sheet-item--danger {
  color: var(--color-danger);
}

.post-menu__text {
  margin: 0;
}
</style>
