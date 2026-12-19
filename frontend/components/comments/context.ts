// What every comment of a tree shares (E09-02, E09-03): the authors read so far, where each branch's reading stands and
// how to read the rest of a branch, and what the forms need: who writes, which comments are still being sent, why a send
// failed and how to send, the person's own comments with how to change and delete them (E09-05), where a deep
// branch opens on a phone (E09-06), and the comments' likes (E10-01). CommentTree
// provides it once, so the nested CommentItems do not pass it down level by level.
import type { InjectionKey, Ref } from 'vue'
import type { CommentModerationKind } from '../../api/comment-moderation'
import type { CommentAuthor } from '../../api/comments'
import type { Likes } from '../../composables/useLikes'
import type { GifOperations } from '../../utils/gifs'
import type { CommentMentionSource } from '../../api/comment-mentions'
import type {
  AttachmentKind,
  AttachmentUpload,
  CommentAttachmentDraft,
} from '../../utils/comment-attachments'

export type BranchStatus = 'loading' | 'error'

/**
 * Which form a comment comes from: `post` for the form under the post, otherwise the id of the comment replied to. It
 * keys the form's draft, its failure and the action repeated after the sign-in.
 */
export type FormTarget = string

export function formTarget(parentId: string | null): FormTarget {
  return parentId ?? 'post'
}

/**
 * A send that did not go through: its text, given back to the form, and the reason shown under it. `blocked`: the
 * author of the post or of the comment replied to blocked the person (E11-06, `403 comments.blocked`), so sending
 * again will not help.
 */
export type CommentFailure = {
  text: string
  message: string
  blocked?: boolean
  /** The attachments of the send (E09-10), given back to the form with the text. */
  attachments?: CommentAttachmentDraft[]
}

export type CommentTreeContext = {
  postId: Readonly<Ref<string>>
  /** The screen is a phone's, asked once for the whole tree: the menus open as bottom sheets. */
  phone: Readonly<Ref<boolean>>
  signedIn: Readonly<Ref<boolean>>
  /** The deepest level a reply may take; no «Ответить» below it. */
  maxDepth: Readonly<Ref<number>>
  /** The post's author closed the comments to the reader (E05-24, ADR-0150): no form and no «Ответить». */
  closed: Readonly<Ref<boolean>>
  authors: Readonly<Ref<ReadonlyMap<string, CommentAuthor | null>>>
  branches: Readonly<Ref<Readonly<Record<string, BranchStatus>>>>
  /** The comments shown before the server kept them, by their local id. */
  pending: Readonly<Ref<Readonly<Record<string, true>>>>
  failures: Readonly<Ref<Readonly<Record<FormTarget, CommentFailure>>>>
  /** The person's own comments: they take «Редактировать» (while the time lasts) and «Удалить». */
  own: Readonly<Ref<Readonly<Record<string, true>>>>
  /** The likes of the comments (E10-01): their counts, the person's marks and the press; `null` shows none. */
  likes: Readonly<Ref<Likes | null>>
  /** The time the menus compare `editableUntil` with, moved on by the tree every half minute. */
  now: Readonly<Ref<number>>
  /** The form to open on arrival: the person came back signed in from the window its button opened. */
  resume: Readonly<Ref<FormTarget | null>>
  /**
   * The address of a branch's own screen when the replies a read left out open there (a phone, E09-06), `null` when
   * «Показать ещё» reads them in place.
   */
  branchLink: Readonly<Ref<((commentId: string) => string) | null>>
  more: (commentId: string) => void
  send: (text: string, parentId: string | null, attachments: CommentAttachmentDraft[]) => void
  /** Uploads a file picked as an attachment of a form (E09-10, ADR-0139). */
  upload: (file: File, kind: AttachmentKind) => Promise<AttachmentUpload>
  /** The GIF search and favourites of the forms (E06-11, ADR-0162); `null` shows no «GIF». */
  gifs: GifOperations | null
  /** Where the forms' suggestion of mentions asks (E09-11, ADR-0165); `null` offers none. */
  mentions: CommentMentionSource | null
  /** Changes an own comment's text: `null` once kept, otherwise the reason to show under the form. */
  edit: (id: string, text: string) => Promise<string | null>
  /** Deletes an own comment: `false` when it failed. */
  remove: (id: string) => Promise<boolean>
  /** The reader wrote the post (E09-12, ADR-0167): the comments under it take «Закрепить» and «Открепить». */
  postAuthor: Readonly<Ref<boolean>>
  /** Pins a comment at the top or takes the pin off: `false` when it failed. */
  pin: (id: string, pinned: boolean) => Promise<boolean>
  /** Deletes a comment with every reply under it, for the post's author (E09-13): `false` when it failed. */
  removeThread: (id: string) => Promise<boolean>
  /** The reader moderates the comments (E15-04b, ADR-0225): others' comments take the moderator's items. */
  moderator: Readonly<Ref<boolean>>
  /**
   * The reader moderates the platform (E19-18, ADR-0256): a guest comment takes «Удалить по запросу автора».
   */
  erasesGuests: Readonly<Ref<boolean>>
  /** A moderator's sanction of a comment, or an erasure on request, was chosen: the page asks for the reason. */
  moderate: (id: string, kind: CommentModerationKind) => void
  /** Forgets a failure once its form has shown it. */
  dismiss: (target: FormTarget) => void
  /** The reader may block the authors of others' comments (E11-06): signed in, with the own comments read. */
  canBlock: Readonly<Ref<boolean>>
  /** The reader blocked `accountId` from a comment's menu: that author's comments fold (ADR-0091). */
  blocked: (accountId: string) => void
  /** The comments new to the reader since the previous opening (E09-08, ADR-0109), marked «новый». */
  fresh: Readonly<Ref<Readonly<Record<string, true>>>>
  /** The comment a link named (E09-07, ADR-0107), highlighted; `null` when none. */
  highlighted: Readonly<Ref<string | null>>
  /** The permanent link of a comment (E09-07): its post's address with `#comment-<id>`; `null` when unknown. */
  commentLink: Readonly<Ref<((commentId: string) => string) | null>>
  /** A guest pressed a form's button: the sign-in window opens instead. */
  signIn: (target: FormTarget) => void
}

export const commentTreeKey: InjectionKey<CommentTreeContext> = Symbol('comment-tree')
