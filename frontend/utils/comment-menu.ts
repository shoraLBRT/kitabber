// The «…» menu of a comment (E09-05, FR-COMMENT, docs/ui/comments.md, ADR-0059). Any reader's item: «Скопировать
// ссылку», the comment's permanent link (E09-07, ADR-0107), when the page knows its post's address. The author's items:
// «Редактировать» while the time to change the text lasts and «Удалить» at any time. A signed-in reader's item on
// someone else's comment: «Заблокировать автора» (E11-06, ADR-0091). The post author's «Закрепить» / «Открепить» on a
// comment under the post (E09-12, ADR-0167) and «Удалить ветку» (E09-13, ADR-0184). Those who moderate the
// comments delete someone else's one and hide its thread, with an undo (E15-04b, ADR-0225). The reader's report comes
// with its own task, into this same list.
import {
  Ban,
  BookmarkMinus,
  BookmarkPlus,
  EyeOff,
  Link,
  ListX,
  Pencil,
  Pin,
  PinOff,
  ShieldX,
  Trash2,
  UserX,
} from 'lucide-vue-next'
import type { BookmarkState } from '../api/bookmarks'
import { canEdit, type Comment } from '../api/comments'
import type { MenuItem } from '../types/ui'
import type { useToast } from '../composables/useToast'
import { t } from '../i18n'

export type CommentMenuAction =
  | 'copy-link'
  | 'bookmark'
  | 'pin'
  | 'unpin'
  | 'edit'
  | 'delete'
  | 'delete-thread'
  | 'block'
  | 'moderate-delete'
  | 'moderate-hide'
  | 'moderate-erase'

export interface CommentMenuItem extends MenuItem {
  id: CommentMenuAction
}

/**
 * The items of a comment's menu: «Скопировать ссылку» first when it has a link (`linked`), «В закладки» when the page
 * offers bookmarks (`bookmark`, the comment's state, E10-07); then the author's for their
 * own comment, or «Заблокировать автора» for someone else's native comment when the reader may block (`canBlock`:
 * signed in) and has not blocked its author yet; none for a deleted comment, a guest's one aside from the link, or
 * one still being sent. The post's author (`postAuthor`) has «Закрепить», or «Открепить» for the pinned one, on any
 * comment under the post itself (E09-12, ADR-0167), after the bookmark; and «Удалить ветку» last (E09-13, ADR-0184) on
 * any comment under the post that is someone else's or has replies — the own one without replies has «Удалить». Who moderates the comments (`moderator`,
 * E15-04b) has «Удалить как модератор» on someone else's, and «Скрыть ветку» when it has replies; a moderator of the
 * platform (`erasesGuests`, E19-18, ADR-0256) has «Удалить по запросу автора» on a guest comment too.
 */
export function commentMenuItems(
  comment: Comment,
  own: boolean,
  now: number,
  canBlock = false,
  linked = false,
  bookmark: BookmarkState | null = null,
  postAuthor = false,
  moderator = false,
  erasesGuests = false,
): CommentMenuItem[] {
  if (comment.deleted) return []
  const items: CommentMenuItem[] = linked
    ? [{ id: 'copy-link', label: t('actions.copyLink'), icon: Link }]
    : []
  if (bookmark) items.push(bookmarkItem(bookmark))
  if (postAuthor && comment.depth === 1)
    items.push(
      comment.pinned
        ? { id: 'unpin', label: t('comments.unpin'), icon: PinOff }
        : { id: 'pin', label: t('comments.pin'), icon: Pin },
    )
  const thread: CommentMenuItem[] =
    postAuthor && (!own || comment.replies > 0)
      ? [{ id: 'delete-thread', label: t('comments.deleteThread'), icon: ListX, danger: true }]
      : []
  if (!own) {
    if (canBlock && comment.kind === 'native' && comment.authorAccountId && !comment.authorBlocked)
      items.push({ id: 'block', label: t('blocks.blockAuthor'), icon: Ban, danger: true })
    if (moderator) {
      const label = t('comments.moderation.delete')
      items.push({ id: 'moderate-delete', label, icon: ShieldX, danger: true })
      if (comment.replies > 0)
        items.push({ id: 'moderate-hide', label: t('comments.moderation.hide'), icon: EyeOff, danger: true })
      if (erasesGuests && comment.kind === 'guest')
        items.push({ id: 'moderate-erase', label: t('comments.moderation.erase'), icon: UserX, danger: true })
    }
    return [...items, ...thread]
  }
  if (canEdit(comment, now)) items.push({ id: 'edit', label: t('actions.edit'), icon: Pencil })
  items.push({ id: 'delete', label: t('actions.delete'), icon: Trash2, danger: true })
  return [...items, ...thread]
}

/** «В закладки» or «Убрать из закладок» (E10-07, ADR-0113); the author of the comment sees how many people keep it. */
export function bookmarkItem(bookmark: BookmarkState): CommentMenuItem {
  const label = bookmark.bookmarked ? t('bookmarks.remove') : t('bookmarks.add')
  return {
    id: 'bookmark',
    label: bookmark.count ? `${label} · ${bookmark.count}` : label,
    icon: bookmark.bookmarked ? BookmarkMinus : BookmarkPlus,
  }
}

/**
 * The full link of a comment (E09-07): its permanent link (`commentPath`) on this site, without a query, so what is
 * copied names the comment and not how the reader came to it.
 */
export function commentUrl(link: string, origin: string): string {
  const url = new URL(link, origin)
  return `${url.origin}${url.pathname}${url.hash}`
}

/** Copies the comment's link and says how it went. */
export async function copyCommentLink(link: string, toast: ReturnType<typeof useToast>): Promise<void> {
  try {
    await navigator.clipboard.writeText(commentUrl(link, window.location.origin))
    toast.show(t('actions.linkCopied'), { tone: 'success' })
  } catch {
    toast.show(t('actions.copyLinkFailed'), { tone: 'error' })
  }
}
