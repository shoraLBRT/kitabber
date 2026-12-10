// The «…» menu of a post (E07-05, FR-POST, docs/ui/post.md, ADR-0053): what it holds depends on who reads. The author
// edits and deletes their post; a reader (a guest too) reports it and copies its link. There is no promotion, no
// donation and no gift (no monetization). A signed-in reader also hides the post from their feeds (E11-07) and blocks
// the author (E11-06). The author opens their post in the editor (E07-16, ADR-0157). An item
// whose feature is not built yet stays hidden behind its flag (E01-14, ADR-0125: composables/useFeatureFlags.ts)
// until its own task turns it on.
import {
  Ban,
  Bell,
  BellOff,
  ChartColumn,
  EyeOff,
  Flag,
  FolderMinus,
  History,
  Link,
  Pencil,
  Pin,
  PinOff,
  Reply,
  Send,
  Trash2,
  Undo2,
  Users,
} from 'lucide-vue-next'
import type { useToast } from '../composables/useToast'
import type { MenuItem } from '../types/ui'
import { canonicalUrl } from './share'
import { t } from '../i18n'

/** The flags of the menu items that wait for their own tasks: reporting (E15-02). */
export interface PostMenuFeatures {
  postReport: boolean
}

export const noPostMenuFeatures: PostMenuFeatures = { postReport: false }

export type PostMenuAction =
  | 'edit'
  | 'reply'
  | 'history'
  | 'stats'
  | 'announce'
  | 'co-author'
  | 'pin'
  | 'unpin'
  | 'topic-pin'
  | 'topic-unpin'
  | 'topic-remove'
  | 'unpublish'
  | 'delete'
  | 'report'
  | 'hide'
  | 'mute-thread'
  | 'unmute-thread'
  | 'copy-link'
  | 'block'

/**
 * Whether the author's post may be pinned at the top of their blog (E04-07, ADR-0126): `unpinned` and `pinned` for a
 * published post in the author's personal blog, `null` for any other (a draft, a post in a topic).
 */
export type PostPinState = 'pinned' | 'unpinned' | null

export interface PostMenuItem extends MenuItem {
  id: PostMenuAction
}

/**
 * The items of the menu: the author's when the reader wrote the post, a reader's otherwise; flagged items only when on.
 * «Заблокировать автора» (E11-06, ADR-0091) only when the reader may block (`canBlock`: signed in, the author known);
 * «Скрыть» (E11-07, ADR-0119) only when the reader may hide the post from their feeds (`canHide`: signed in, published).
 * The author pins their post in the blog or takes the pin off (E04-07, ADR-0126) when `pin` says the post may be pinned,
 * and takes their published post off (E07-08, ADR-0155) when `canUnpublish` says so (published, not a repost).
 * The author opens the history of versions (E07-09, ADR-0156) when `canViewHistory` says so (published once, not a repost),
 * and opens the post in the editor (E07-16, ADR-0157) when `canEdit` says so (not a repost). «Ответить постом» (E07-10,
 * ADR-0163) opens the editor with someone else's post as a reply's target when `canReply` says so (published, not a
 * repost); the author replies from the list of replies. A moderator or the owner of the post's topic (E11-09, ADR-0186)
 * pins it at the top of the topic or takes the pin off and removes it from the topic, whoever wrote it, when `topic`
 * says the reader runs the topic (the post published in it). «Отписаться от треда» or its way back (E12-08, ADR-0214) is for
 * any signed-in reader of a published post, the author too: `threadMuted` is `null` for the others. «Соавтор» (E07-13,
 * ADR-0232) is for the author and for the co-author, who is otherwise a reader that may edit. «Статистика» (E16-19,
 * ADR-0251) is for the author and the co-author of a published post when `canViewStats` says so. «Анонсировать в
 * Telegram» (E19-19, ADR-0257) is for the author of a published post written here when `canAnnounce` says so: one of
 * their channels has announcements on.
 */
export function postMenuItems(
  own: boolean,
  features: PostMenuFeatures,
  canBlock = false,
  canHide = false,
  pin: PostPinState = null,
  canUnpublish = false,
  canViewHistory = false,
  canEdit = false,
  canReply = false,
  topic: PostPinState = null,
  threadMuted: boolean | null = null,
  canCoAuthor = false,
  canViewStats = false,
  canAnnounce = false,
): PostMenuItem[] {
  const stats: PostMenuItem | false = canViewStats && {
    id: 'stats',
    label: t('stats.open'),
    icon: ChartColumn,
  }
  const edit: PostMenuItem | false = canEdit && { id: 'edit', label: t('actions.edit'), icon: Pencil }
  const coAuthor: PostMenuItem | false = canCoAuthor && {
    id: 'co-author',
    label: t('coAuthor.title'),
    icon: Users,
  }
  const thread: PostMenuItem | false =
    threadMuted !== null &&
    (threadMuted
      ? { id: 'unmute-thread', label: t('notifications.unmuteThread'), icon: Bell }
      : { id: 'mute-thread', label: t('notifications.muteThread'), icon: BellOff })
  const moderation: (PostMenuItem | false)[] = [
    topic === 'unpinned' && { id: 'topic-pin', label: t('post.topicPin'), icon: Pin },
    topic === 'pinned' && { id: 'topic-unpin', label: t('post.topicUnpin'), icon: PinOff },
    topic !== null && { id: 'topic-remove', label: t('post.topicRemove'), icon: FolderMinus, danger: true },
  ]
  const items: (PostMenuItem | false)[] = own
    ? [
        edit,
        pin === 'unpinned' && { id: 'pin', label: t('post.pin'), icon: Pin },
        pin === 'pinned' && { id: 'unpin', label: t('post.unpin'), icon: PinOff },
        canViewHistory && { id: 'history', label: t('versions.open'), icon: History },
        stats,
        canAnnounce && { id: 'announce', label: t('telegram.announce.open'), icon: Send },
        coAuthor,
        canUnpublish && { id: 'unpublish', label: t('post.unpublish'), icon: Undo2 },
        thread,
        ...moderation,
        { id: 'delete', label: t('actions.delete'), icon: Trash2, danger: true },
      ]
    : [
        canCoAuthor && edit,
        canCoAuthor && stats,
        coAuthor,
        canReply && { id: 'reply', label: t('replies.write'), icon: Reply },
        features.postReport && { id: 'report', label: t('actions.report'), icon: Flag },
        canHide && { id: 'hide', label: t('actions.hide'), icon: EyeOff },
        thread,
        { id: 'copy-link', label: t('actions.copyLink'), icon: Link },
        ...moderation,
        canBlock && { id: 'block', label: t('blocks.blockAuthor'), icon: Ban, danger: true },
      ]
  return items.filter((item): item is PostMenuItem => Boolean(item))
}

/** Copies the canonical link of a post (utils/share.ts) and says so in a toast: the share list and the menu item. */
export async function copyPostLink(path: string, toast: ReturnType<typeof useToast>): Promise<void> {
  try {
    await navigator.clipboard.writeText(canonicalUrl(path, window.location.origin))
    toast.show(t('actions.linkCopied'), { tone: 'success' })
  } catch {
    toast.show(t('actions.copyLinkFailed'), { tone: 'error' })
  }
}
