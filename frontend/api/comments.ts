// The comment tree under a post (E09-02, FR-COMMENT, ADR-0048, ADR-0054). The API gives comments in the order of the
// tree, some levels down, each with the number of replies under it at any depth; the replies a read left out come
// with the branch of their comment («Показать ещё N ответов»). The page keeps the comments as that one ordered list and
// builds the nested tree from it, so a loaded branch only takes the place of its comment's part of the list.
import { antispamRefusal } from './antispam'
import type { ApiClient, components } from './client'
import type { Profile } from './profiles'
import { t } from '../i18n'

export type Comment = components['schemas']['CommentView']
export type CommentTree = components['schemas']['CommentTreeView']

/** A picture or a video of a comment (E09-10, ADR-0139): its file, and for a picture its size, sources and preview. */
export type CommentAttachment = components['schemas']['CommentAttachmentView']

/** An uploaded file a new comment attaches; a picture with its size. */
export type CommentAttachmentInput = components['schemas']['CommentAttachmentInput']

/**
 * The comments as they were read. `blocked`: the post is blocked on a request of an authority (#563, ADR-0191), so its
 * comments answer 451 as the post does, and asking again changes nothing.
 */
export type CommentsLookup =
  { status: 'found'; tree: CommentTree } | { status: 'blocked' } | { status: 'error' }

/**
 * What the comments block shows: the skeleton, a failure with «Повторить», that the law keeps them back, or the comments in the order of the tree
 * with the deepest level a reply may take (`maxDepth`, CommentLimits on the server).
 */
export type CommentsState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'not-found' }
  | { status: 'blocked' }
  | { status: 'found'; comments: Comment[]; maxDepth: number; closed?: CommentsClosed | null }

/**
 * Why the reader may not write under the post (E05-24, ADR-0150), as the server tells with the tree: the author closed
 * the comments (`nobody`) or keeps them for the subscribers of their blog (`subscribers`). The person's own answer
 * (`/comments/mine`) may also say `blocked`: the author blocked them (ADR-0091, ADR-0166). The comments written stay.
 */
export type CommentsClosed = 'nobody' | 'subscribers' | 'blocked'

const closedForms: readonly CommentsClosed[] = ['nobody', 'subscribers', 'blocked']

/** The closed form the tree names; `null` when the reader may write. */
export function commentsClosedOf(value: string | null | undefined): CommentsClosed | null {
  return closedForms.find((form) => form === value) ?? null
}

/**
 * How many levels of replies one read brings (docs/ui/comments.md): six on a wide screen, three on a phone, where the
 * branch line takes the room of the text. Deeper replies come by the button, the same number of levels at a time.
 */
export const commentLevels = { wide: 6, phone: 3 } as const

/**
 * The order of the comments under a post (E09-04, ADR-0058), kept by the server: «Популярные» — the threads with the
 * most replies first, the older among equals; «По дате» — the newest first. Replies keep the order of the tree.
 */
export type CommentSort = 'popular' | 'date'

export const commentSorts: readonly { id: CommentSort; label: string }[] = [
  { id: 'popular', label: t('comments.sortPopular') },
  { id: 'date', label: t('comments.sortDate') },
]

export function isCommentSort(value: unknown): value is CommentSort {
  return value === 'popular' || value === 'date'
}

/**
 * Which comments the tree shows by where they were written (E19-14, ADR-0248): all of them together, only those written
 * on the platform, or only the guest ones carried over from the channel's discussion group in Telegram. The choice is
 * the reader's, on the page: the tree comes whole and is filtered here.
 */
export type CommentOrigin = 'all' | 'platform' | 'telegram'

export const commentOrigins: readonly { id: CommentOrigin; label: string }[] = [
  { id: 'all', label: t('comments.originAll') },
  { id: 'platform', label: t('comments.originPlatform') },
  { id: 'telegram', label: t('comments.originTelegram') },
]

/** Whether any comment of the tree came from Telegram: only then is there a choice to offer. */
export function hasGuestComments(comments: readonly Comment[]): boolean {
  return comments.some((comment) => comment.kind === 'guest')
}

/**
 * The comments of the threads that came from `origin`, in the order given. A thread goes by its first comment: a guest
 * comment takes no reply on the platform, and a guest reply comes only under a guest comment, so a thread is of one kind.
 */
export function commentsOfOrigin(comments: readonly Comment[], origin: CommentOrigin): readonly Comment[] {
  if (origin === 'all') return comments
  const byId = new Map(comments.map((comment) => [comment.id, comment]))
  const rootOf = (comment: Comment): Comment => {
    let current = comment
    let parent = current.parentId ? byId.get(current.parentId) : undefined
    while (parent) {
      current = parent
      parent = current.parentId ? byId.get(current.parentId) : undefined
    }
    return current
  }
  const wanted = origin === 'telegram'
  return comments.filter((comment) => (rootOf(comment).kind === 'guest') === wanted)
}

/** The comments under a post, `levels` levels down, in the order `sort`. */
export async function loadComments(
  client: ApiClient,
  postId: string,
  levels: number,
  sort: CommentSort = 'popular',
): Promise<CommentsLookup> {
  try {
    const { data, response } = await client.GET('/api/v1/posts/{postId}/comments', {
      params: { path: { postId }, query: { levels, sort } },
    })
    if (data) return { status: 'found', tree: data }
    return response.status === 451 ? { status: 'blocked' } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** A branch read: found, the comment is not there (deleted with no replies, a wrong address), or the read failed. */
export type BranchLookup = CommentsLookup | { status: 'not-found' }

/** A comment and the replies under it, `levels` levels below it. */
export async function loadBranch(
  client: ApiClient,
  commentId: string,
  levels: number,
): Promise<BranchLookup> {
  try {
    const { data, response } = await client.GET('/api/v1/comments/{id}/branch', {
      params: { path: { id: commentId }, query: { levels } },
    })
    if (data) return { status: 'found', tree: data }
    if (response.status === 451) return { status: 'blocked' }
    return response.status === 404 ? { status: 'not-found' } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/**
 * The screen of one branch (E09-06, docs/ui/comments.md): `<post address>/comments/<comment id>`. On a phone a branch
 * deeper than one read opens there, its comment at the left edge, instead of narrowing the text level by level.
 */
export function branchPath(postPath: string, commentId: string): string {
  return `${postPath}/comments/${commentId}`
}

/**
 * The address fragment that names a comment on its post's page (E08-15, ADR-0062): `#comment-<id>`, the id of the
 * comment's title in the tree. The page brings it into view once the comments are read.
 */
export function commentHash(commentId: string): string {
  return `#comment-${commentId}`
}

/** The comment a post page's address fragment names (`#comment-<id>`), or `null`. */
export function commentOfHash(hash: string): string | null {
  const match = /^#comment-([0-9a-fA-F-]{36})$/.exec(hash)
  return match?.[1] ? match[1].toLowerCase() : null
}

/**
 * The permanent link of a comment (E09-07, ADR-0107): its post's canonical address with `#comment-<id>`. The address of
 * the post page or of a branch's screen with that fragment brings the comment into view and highlights it.
 */
export function commentPath(postPath: string, commentId: string): string {
  return `${postPath}${commentHash(commentId)}`
}

/** Where a comment stands in its post's tree (E09-07): its level and the comments above it, root first. */
export type CommentPlace = components['schemas']['CommentPlaceView']

/** The place of a comment of a published post; `null` when there is none or the read failed. */
export async function loadCommentPlace(client: ApiClient, commentId: string): Promise<CommentPlace | null> {
  try {
    const { data } = await client.GET('/api/v1/comments/{id}/place', { params: { path: { id: commentId } } })
    return data ?? null
  } catch {
    return null
  }
}

/**
 * The comment to read the rest of the branch from so the comment at `place` comes in (E09-07): the deepest of its
 * ancestors that is shown; `null` when none is.
 */
export function nearestShown(comments: readonly Comment[], place: CommentPlace): string | null {
  const shown = new Set(comments.map((comment) => comment.id))
  return place.ancestors.findLast((id) => shown.has(id)) ?? null
}

/**
 * The root of the branch screen that shows the comment at `place` on a phone (E09-07, ADR-0060): the ancestor `levels`
 * levels above it, so one read of the screen reaches it with the most of its thread above; the root of the thread
 * when it is not that deep.
 */
export function branchRootOf(place: CommentPlace, levels: number): string {
  const index = Math.max(0, place.depth - 1 - levels)
  return place.ancestors[index] ?? place.id
}

/**
 * A comment in the nested tree: its replies that were read, and how many replies under it a read left out right there
 * — the ones not under any reply that was read, so «Показать ещё» stands where the tree stops, not above it.
 */
export type CommentNode = { comment: Comment; replies: CommentNode[]; hidden: number }

/** The nested tree of comments in the order of the tree, one pass: a comment's replies are the deeper ones after it. */
export function nestComments(comments: readonly Comment[]): CommentNode[] {
  const roots: CommentNode[] = []
  const open: CommentNode[] = []
  for (const comment of comments) {
    while (open.length > 0 && open[open.length - 1]!.comment.depth >= comment.depth) open.pop()
    const node: CommentNode = { comment, replies: [], hidden: comment.replies }
    const parent = open[open.length - 1]
    if (parent) {
      parent.replies.push(node)
      // The reply and everything under it are the parent's, accounted for by the reply.
      parent.hidden = Math.max(0, parent.hidden - 1 - comment.replies)
    } else {
      roots.push(node)
    }
    open.push(node)
  }
  return roots
}

const sizeOf = (node: CommentNode): number => node.replies.reduce((sum, reply) => sum + sizeOf(reply), 1)

/**
 * The first `count` comments of the tree in document order (#449). A branch that fits is the same object, so it is not
 * drawn again as the count grows; one that is cut offers no «Показать ещё» until the rest of it is there.
 */
export function firstComments(nodes: readonly CommentNode[], count: number): CommentNode[] {
  const first: CommentNode[] = []
  let left = count
  for (const node of nodes) {
    if (left <= 0) break
    const size = sizeOf(node)
    first.push(size <= left ? node : { ...node, replies: firstComments(node.replies, left - 1), hidden: 0 })
    left -= size
  }
  return first
}

/**
 * The comments with a loaded branch in place of its comment's part: the comment and everything under it give way to the
 * branch, which begins with that comment. A branch of a comment that is not shown changes nothing.
 */
export function withBranch(comments: readonly Comment[], branch: readonly Comment[]): Comment[] {
  const root = branch[0]
  const at = root ? comments.findIndex((comment) => comment.id === root.id) : -1
  if (at < 0) return [...comments]
  let end = at + 1
  while (end < comments.length && comments[end]!.depth > comments[at]!.depth) end++
  return [...comments.slice(0, at), ...branch, ...comments.slice(end)]
}

/** Every comment under the post: each reply to it and everything under that. */
export function commentCount(comments: readonly Comment[]): number {
  return comments
    .filter((comment) => comment.parentId === null)
    .reduce((sum, root) => sum + 1 + root.replies, 0)
}

/** «3 ответа», «5 ответов», «21 ответ». */
export function repliesText(count: number): string {
  return t('comments.replies', { count })
}

/** The authors of native comments no profile is known for yet, each once. */
export function unknownAuthors(comments: readonly Comment[], known: ReadonlyMap<string, unknown>): string[] {
  const ids = comments.flatMap((comment) => (comment.authorAccountId ? [comment.authorAccountId] : []))
  return [...new Set(ids)].filter((id) => !known.has(id))
}

/**
 * What a comment shows of its author: the name, the avatar and the address of the personal blog. A tree and the lists of
 * comments carry it (`CommentAuthorView`, #367, #724); a profile read on its own (`loadAuthors`) has it too.
 */
export type CommentAuthor = Pick<Profile, 'id' | 'name' | 'nickname' | 'avatarSources'> & {
  avatarUrl?: string | null
}

/**
 * The authors an answer with comments carries (#367, #724, ADR-0054), by account: every author of a native comment it
 * shows, `null` for one whose blog the answer leaves out (missing, frozen or erased), so no profile is asked for per
 * author. An answer without `authors` gives none: a tree then reads those authors one by one.
 */
export function authorsOf(
  comments: readonly { authorAccountId?: string | null }[],
  authors: readonly components['schemas']['CommentAuthorView'][] | null | undefined,
): Map<string, CommentAuthor | null> {
  const found = new Map<string, CommentAuthor | null>()
  if (!authors) return found
  for (const comment of comments) if (comment.authorAccountId) found.set(comment.authorAccountId, null)
  for (const author of authors) found.set(author.accountId, author)
  return found
}

/** How many author profiles are asked for at the same time. */
export const authorLookups = 6

/**
 * The personal blogs of these accounts — the name and the avatar of a comment. A profile that cannot be read is
 * `null`: the comment goes without its author's name rather than failing.
 */
export async function loadAuthors(
  client: ApiClient,
  accountIds: readonly string[],
): Promise<Map<string, Profile | null>> {
  const found = new Map<string, Profile | null>()
  const queue = [...accountIds]
  const next = async (): Promise<void> => {
    const accountId = queue.shift()
    if (!accountId) return
    try {
      const { data } = await client.GET('/api/v1/profiles/by-account/{accountId}', {
        params: { path: { accountId } },
      })
      found.set(accountId, data ?? null)
    } catch {
      found.set(accountId, null)
    }
    return next()
  }
  await Promise.all(Array.from({ length: Math.min(authorLookups, queue.length) }, next))
  return found
}

/**
 * What became of a comment sent (E09-03): the comment the server kept; a refusal with the server's reason (an empty
 * text, a branch too deep); the author of the post or of the comment replied to blocked the person (E11-06,
 * `403 comments.blocked`, ADR-0091); the person is not signed in any more; or the request failed and may be sent again.
 */
export type CommentSend =
  | { status: 'sent'; comment: Comment }
  | { status: 'refused'; message: string }
  | { status: 'blocked' }
  | { status: 'unauthorized' }
  | { status: 'error' }

/** The problem code of a comment its author's black list does not let through (CommentEndpoints.BlockedCode). */
export const commentBlockedCode = 'comments.blocked'

/** The problem code of a comment the post's author does not take from the person (CommentEndpoints.ClosedCode). */
export const commentClosedCode = 'comments.closed'

/** Writes a comment under the post, or a reply to `parentId`, with its attachments (E09-10): POST /posts/{postId}/comments. */
export async function sendComment(
  client: ApiClient,
  postId: string,
  text: string,
  parentId: string | null,
  attachments: readonly CommentAttachmentInput[] = [],
): Promise<CommentSend> {
  try {
    const { data, error, response } = await client.POST('/api/v1/posts/{postId}/comments', {
      params: { path: { postId } },
      body: { text, parentId, attachments: attachments.length > 0 ? [...attachments] : null },
    })
    if (data) return { status: 'sent', comment: data }
    if (response.status === 400) {
      const errors = (error as { errors?: Record<string, string[]> } | undefined)?.errors ?? {}
      return { status: 'refused', message: Object.values(errors).flat()[0] ?? t('comments.refused') }
    }
    if (response.status === 401) return { status: 'unauthorized' }
    const spam = antispamRefusal(response.status, error)
    if (spam) return { status: 'refused', message: spam }
    const problem = error as { code?: string; detail?: string } | undefined
    if (response.status === 403 && problem?.code === commentBlockedCode) return { status: 'blocked' }
    // The author closed the comments meanwhile (ADR-0150): the server's reason goes under the form.
    if (response.status === 403 && problem?.code === commentClosedCode)
      return { status: 'refused', message: problem.detail ?? t('comments.closedNobody') }
    // The post was blocked on a request of an authority while the page was open (#563, ADR-0191).
    if (response.status === 451) return { status: 'refused', message: t('comments.legallyBlocked') }
    return { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/**
 * The comments with a new one where the tree puts it (E09-03): a reply after the replies of its parent that were read,
 * a comment under the post where the order `sort` puts a new thread with no replies — at the end of «Популярные», at
 * the top of «По дате»; every comment above it counts one reply more. A reply to a comment that is not shown changes
 * nothing.
 */
export function withComment(
  comments: readonly Comment[],
  added: Comment,
  sort: CommentSort = 'popular',
): Comment[] {
  if (added.parentId === null) {
    if (sort !== 'date') return [...comments, added]
    // The pinned thread stays first (E09-12, ADR-0167): the newest comes right after it.
    let top = comments[0]?.pinned ? 1 : 0
    while (top > 0 && top < comments.length && comments[top]!.depth > 1) top++
    return [...comments.slice(0, top), added, ...comments.slice(top)]
  }
  const at = comments.findIndex((comment) => comment.id === added.parentId)
  if (at < 0) return [...comments]
  let end = at + 1
  while (end < comments.length && comments[end]!.depth > comments[at]!.depth) end++
  const above = ancestors(comments, added.parentId)
  const counted = comments.map((comment) =>
    above.has(comment.id) ? { ...comment, replies: comment.replies + 1 } : comment,
  )
  return [...counted.slice(0, end), added, ...counted.slice(end)]
}

/** The comments without one that has no replies, every comment above it counting one reply less: a send undone. */
export function withoutComment(comments: readonly Comment[], id: string): Comment[] {
  const removed = comments.find((comment) => comment.id === id)
  if (!removed) return [...comments]
  const above = removed.parentId === null ? new Set<string>() : ancestors(comments, removed.parentId)
  return comments
    .filter((comment) => comment.id !== id)
    .map((comment) =>
      above.has(comment.id) ? { ...comment, replies: Math.max(0, comment.replies - 1) } : comment,
    )
}

/** The comments with `id` replaced by `next` in the same place: the server's comment takes the sent one's place. */
export function replaceComment(comments: readonly Comment[], id: string, next: Comment): Comment[] {
  return comments.map((comment) => (comment.id === id ? { ...next, replies: comment.replies } : comment))
}

/** The comment `id` and every comment above it. */
function ancestors(comments: readonly Comment[], id: string): Set<string> {
  const byId = new Map(comments.map((comment) => [comment.id, comment]))
  const found = new Set<string>()
  for (let current = byId.get(id); current && !found.has(current.id);) {
    found.add(current.id)
    current = current.parentId === null ? undefined : byId.get(current.parentId)
  }
  return found
}

/**
 * Whether a native comment may reply to this one: not to a deleted one (ADR-0059) or a guest one (FR-TG-6), not past
 * `maxDepth` levels.
 */
export function canReply(comment: Comment, maxDepth: number): boolean {
  return !comment.deleted && comment.kind !== 'guest' && comment.depth < maxDepth
}

/**
 * Whether the author may still change the text of a comment (E09-05, ADR-0059): before `editableUntil`, the end of the
 * time the server gives. The server checks it again; past it, the comment can only be deleted.
 */
export function canEdit(comment: Comment, now: number = Date.now()): boolean {
  return !comment.deleted && comment.editableUntil !== null && Date.parse(comment.editableUntil) > now
}

/**
 * What became of a changed text (E09-05): the comment as the server keeps it; a refusal with the reason (an empty text,
 * the time to change it is over, the comment is gone); the person is not signed in any more; or the request failed.
 */
export type CommentEdit =
  | { status: 'edited'; comment: Comment }
  | { status: 'refused'; message: string }
  | { status: 'unauthorized' }
  | { status: 'error' }

const editRefused: Readonly<Record<number, string>> = {
  403: t('comments.editExpired'),
  404: t('comments.alreadyDeleted'),
  451: t('comments.legallyBlocked'),
}

/** Changes the text of the person's own comment: PATCH /comments/{id}. */
export async function editComment(client: ApiClient, id: string, text: string): Promise<CommentEdit> {
  try {
    const { data, error, response } = await client.PATCH('/api/v1/comments/{id}', {
      params: { path: { id } },
      body: { text },
    })
    if (data) return { status: 'edited', comment: data }
    if (response.status === 400) {
      const errors = (error as { errors?: Record<string, string[]> } | undefined)?.errors ?? {}
      return { status: 'refused', message: Object.values(errors).flat()[0] ?? t('comments.textRefused') }
    }
    if (response.status === 401) return { status: 'unauthorized' }
    const spam = antispamRefusal(response.status, error)
    if (spam) return { status: 'refused', message: spam }
    const refused = editRefused[response.status]
    return refused ? { status: 'refused', message: refused } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** Deletes the person's own comment: DELETE /comments/{id}; the status of the API, 0 when it could not be reached. */
export async function deleteComment(client: ApiClient, id: string): Promise<number> {
  try {
    const { response } = await client.DELETE('/api/v1/comments/{id}', { params: { path: { id } } })
    return response.status
  } catch {
    return 0
  }
}

/**
 * Deletes a comment with every reply under it (E09-13, ADR-0184): DELETE /comments/{id}/thread, for the post's author
 * only; the status of the API, 0 when it could not be reached.
 */
export async function deleteCommentThread(client: ApiClient, id: string): Promise<number> {
  try {
    const { response } = await client.DELETE('/api/v1/comments/{id}/thread', { params: { path: { id } } })
    return response.status
  } catch {
    return 0
  }
}

/**
 * The comments after the post's author deleted the thread of `id`, as the server does it (E09-13, ADR-0184): the
 * comment and every reply under it go, each comment above counts their number less, and each stub above left with no
 * replies goes too (ADR-0059).
 */
export function withoutThread(comments: readonly Comment[], id: string): Comment[] {
  const deleted = comments.find((comment) => comment.id === id)
  if (!deleted) return [...comments]
  const byId = new Map(comments.map((comment) => [comment.id, comment]))
  const under = (comment: Comment): boolean => {
    for (let parentId = comment.parentId; parentId !== null;) {
      if (parentId === id) return true
      parentId = byId.get(parentId)?.parentId ?? null
    }
    return false
  }
  const gone = 1 + deleted.replies
  const above = deleted.parentId === null ? new Set<string>() : ancestors(comments, deleted.parentId)
  let rest = comments
    .filter((comment) => comment.id !== id && !under(comment))
    .map((comment) =>
      above.has(comment.id) ? { ...comment, replies: Math.max(0, comment.replies - gone) } : comment,
    )
  for (let parentId = deleted.parentId; parentId !== null;) {
    const parent = rest.find((comment) => comment.id === parentId)
    if (!parent?.deleted || parent.replies > 0) break
    rest = withoutComment(rest, parent.id)
    parentId = parent.parentId
  }
  return rest
}

/**
 * Pins a comment at the top of its post's comments or takes the pin off (E09-12, ADR-0167): PUT or DELETE
 * /comments/{id}/pin, for the post's author only; the status of the API, 0 when it could not be reached.
 */
export async function pinComment(client: ApiClient, id: string, pinned: boolean): Promise<number> {
  try {
    const options = { params: { path: { id } } }
    const { response } = pinned
      ? await client.PUT('/api/v1/comments/{id}/pin', options)
      : await client.DELETE('/api/v1/comments/{id}/pin', options)
    return response.status
  } catch {
    return 0
  }
}

/**
 * The comments with `id` pinned (E09-12, ADR-0167): its thread first and marked, the previous pinned one unmarked where
 * it stands; `null` takes the pin off, the comment staying where it is until the next read puts it in order.
 */
export function withPinned(comments: readonly Comment[], id: string | null): Comment[] {
  const marked = comments.map((comment) =>
    comment.pinned || comment.id === id ? { ...comment, pinned: comment.id === id } : comment,
  )
  const at = marked.findIndex((comment) => comment.id === id && comment.depth === 1)
  if (at < 0) return marked
  let end = at + 1
  while (end < marked.length && marked[end]!.depth > 1) end++
  return [...marked.slice(at, end), ...marked.slice(0, at), ...marked.slice(end)]
}

/**
 * The person's own answers about the post's comments (E09-05): `ids` take «Редактировать» and «Удалить»; `held` are
 * their comments the antispam holds for a moderator (E15-23a, ADR-0183), hidden from the tree read without the token,
 * which the page puts back for them marked «На проверке».
 */
export type OwnComments = {
  ids: string[]
  closed?: CommentsClosed | null
  postAuthor?: boolean
  held?: Comment[]
}

/** The person's comments under the post, which take «Редактировать» and «Удалить»; none when they cannot be read. */
export async function loadOwnComments(client: ApiClient, postId: string): Promise<OwnComments> {
  try {
    const { data } = await client.GET('/api/v1/posts/{postId}/comments/mine', {
      params: { path: { postId } },
    })
    // Whether the person may write (E05-24, ADR-0150): the tree is read without their token, so it comes here; so
    // does whether they wrote the post, which lets them pin a comment (E09-12, ADR-0167).
    return data
      ? {
          ids: data.ids,
          closed: commentsClosedOf(data.closed),
          postAuthor: data.postAuthor === true,
          held: data.held ?? [],
        }
      : { ids: [] }
  } catch {
    return { ids: [] }
  }
}

/** The comments new to the reader since the previous opening of the post's comments (E09-08, ADR-0109). */
export type CommentVisit = { previousVisitAt: string | null; newIds: string[] }

export const noVisit: CommentVisit = { previousVisitAt: null, newIds: [] }

/**
 * Opens the comments of the post `postId` for the signed-in reader (E09-08, ADR-0109): the comments new since the
 * previous opening, which moves on to now. The site's server calls it with the person's token; a failure has none new.
 */
export async function visitComments(client: ApiClient, postId: string): Promise<CommentVisit> {
  try {
    const { data } = await client.POST('/api/v1/posts/{postId}/comments/visit', {
      params: { path: { postId } },
    })
    return data ? { previousVisitAt: data.previousVisitAt ?? null, newIds: data.newIds } : noVisit
  } catch {
    return noVisit
  }
}

/**
 * The new comments the button «К следующему новому» goes through (E09-08), in the order they are shown, then the ones
 * not read yet in the order of the tree; `withUnread: false` (a phone, where a deep branch opens on its own screen)
 * leaves the unread ones out. The ones already gone to are not in it: the next one is the first of the list, and an
 * empty list hides the button.
 */
export function newCommentsOrder(
  comments: readonly Comment[],
  newIds: readonly string[],
  gone: ReadonlySet<string>,
  withUnread: boolean,
): string[] {
  const fresh = new Set(newIds)
  const shown = comments.filter((c) => fresh.has(c.id) && !c.deleted).map((c) => c.id)
  const shownIds = new Set(comments.map((c) => c.id))
  const unread = withUnread ? newIds.filter((id) => !shownIds.has(id)) : []
  return [...shown, ...unread].filter((id) => !gone.has(id))
}

/** The comments with the changed text of `edited` in its place; the replies read stay as they are. */
export function withEdited(comments: readonly Comment[], edited: Comment): Comment[] {
  return comments.map((comment) =>
    comment.id === edited.id
      ? {
          ...comment,
          text: edited.text,
          mentions: edited.mentions,
          editedAt: edited.editedAt,
          editableUntil: edited.editableUntil,
        }
      : comment,
  )
}

/**
 * The comments once the reader blocked `accountId` (E11-06, ADR-0091): that author's comments come folded, as the
 * server marks them on the next read.
 */
export function withAuthorBlocked(comments: readonly Comment[], accountId: string): Comment[] {
  const blocked = accountId.toLowerCase()
  return comments.map((comment) =>
    comment.authorAccountId?.toLowerCase() === blocked ? { ...comment, authorBlocked: true } : comment,
  )
}

/**
 * The comments after `id` is deleted, as the server does it (ADR-0059): a comment with replies becomes their stub
 * «Комментарий удалён» with no author and no text; one without replies goes, and so does each stub above it that is
 * left with no replies.
 */
export function withDeleted(comments: readonly Comment[], id: string): Comment[] {
  const deleted = comments.find((comment) => comment.id === id)
  if (!deleted) return [...comments]
  if (deleted.replies > 0) {
    const stub = {
      deleted: true,
      text: '',
      authorAccountId: null,
      guest: null,
      editedAt: null,
      editableUntil: null,
      attachments: [],
      // A stub is not pinned (ADR-0167).
      pinned: false,
    }
    return comments.map((comment) => (comment.id === id ? { ...comment, ...stub } : comment))
  }
  let rest = withoutComment(comments, id)
  for (let parentId = deleted.parentId; parentId !== null;) {
    const parent = rest.find((comment) => comment.id === parentId)
    if (!parent?.deleted || parent.replies > 0) break
    rest = withoutComment(rest, parent.id)
    parentId = parent.parentId
  }
  return rest
}

/**
 * The realtime event of a new comment under a post (E09-09, ADR-0112), in the topic `post:<id>`: where it stands and
 * nothing more. The page reads the comment itself, so the authors the reader blocked come folded as in any read.
 */
export const commentPostedType = 'comments.posted'

export type CommentPosted = { commentId: string; postId: string; parentId: string | null }

/**
 * A comment that came in real time as the reader gets it (E09-09, ADR-0112), read by the site's server with the
 * person's token so the API marks the authors they blocked: `comment` is `null` when it is not to be shown as new —
 * gone, under another post, the reader's own, deleted or by an author they blocked. `own` are the reader's own
 * comments under the post, which the page learns on the way.
 */
export type CommentArrival = { comment: Comment | null; own: string[] }

export async function loadCommentArrival(
  client: ApiClient,
  postId: string,
  commentId: string,
): Promise<CommentArrival> {
  const [found, { ids: own }] = await Promise.all([
    loadBranch(client, commentId, 1),
    loadOwnComments(client, postId),
  ])
  const comment =
    found.status === 'found' && found.tree.postId === postId
      ? (found.tree.comments.find((c) => c.id === commentId) ?? null)
      : null
  const shown = comment !== null && !comment.deleted && !comment.authorBlocked && !own.includes(comment.id)
  return { comment: shown ? comment : null, own }
}

/** Reads the data of a `comments.posted` event; `null` when it is not one. */
export function parseCommentPosted(data: unknown): CommentPosted | null {
  if (typeof data !== 'object' || data === null) return null
  const { commentId, postId, parentId } = data as Record<string, unknown>
  if (typeof commentId !== 'string' || typeof postId !== 'string') return null
  if (parentId !== null && parentId !== undefined && typeof parentId !== 'string') return null
  return { commentId, postId, parentId: parentId ?? null }
}

/**
 * The comments with one that came in real time put in (E09-09): under its parent when the parent is shown, as a sent
 * one is; otherwise only counted as a reply of each of its `ancestors` that is shown, so «Показать ещё» under the
 * deepest of them brings it. Already there, it changes nothing.
 */
export function withArrived(
  comments: readonly Comment[],
  arrived: Comment,
  ancestors: readonly string[],
  sort: CommentSort = 'popular',
): Comment[] {
  if (comments.some((comment) => comment.id === arrived.id)) return [...comments]
  if (arrived.parentId === null || comments.some((comment) => comment.id === arrived.parentId))
    return withComment(comments, arrived, sort)
  const above = new Set(ancestors)
  return comments.map((comment) =>
    above.has(comment.id) ? { ...comment, replies: comment.replies + 1 } : comment,
  )
}
