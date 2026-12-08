// The browser's copy of an unsaved edit of a published post (E07-16, ADR-0157): the editor sends nothing to the
// server while the author types, so what they changed waits in localStorage until «Сохранить» — a closed tab or a
// reload does not lose it. Every open editor keeps its own record (`posts.edit.<post>:<editor>`), so two tabs never
// overwrite each other's copy; opening the post again brings the newest record back with the revision it was written
// from, and a stale one then meets the server's conflict instead of overwriting the post. The prefix is not the
// drafts' one (utils/post-draft.ts): an edit never turns into a separate draft.
import type { PostDocument } from '../editor/document'
import type { CommentPolicy } from '../api/posts'
import { plainText } from './footnotes'

export const postEditPrefix = 'posts.edit'

/** What the editor keeps of an unsaved edit in the browser. */
export interface LocalPostEdit {
  postId: string
  /** The revision of the post the text was written from (ADR-0131). */
  revision: number
  title: string
  body: PostDocument
  cover: string | null
  comments: CommentPolicy
  /** Whether search engines are asked not to index it (ADR-0228); missing in a record written before the choice. */
  noIndex?: boolean
  /** When the record was written, ms since the epoch: the newest one wins when several wait. */
  savedAt?: number
}

export interface StoredPostEdit {
  tab: string
  edit: LocalPostEdit
}

const part = (postId: string) => `${postEditPrefix}.${postId}:`

export function postEditKey(postId: string, tab: string): string {
  return `${part(postId)}${tab}`
}

function parse(raw: string | null | undefined): LocalPostEdit | null {
  if (!raw) return null
  try {
    const edit = JSON.parse(raw) as LocalPostEdit
    return edit &&
      typeof edit === 'object' &&
      typeof edit.revision === 'number' &&
      Array.isArray(edit.body?.blocks)
      ? edit
      : null
  } catch {
    return null
  }
}

/** The newest unsaved edit of the post the browser keeps, whichever editor wrote it; `null` when none waits. */
export function recoverPostEdit(storage: Storage | undefined, postId: string): StoredPostEdit | null {
  let newest: StoredPostEdit | null = null
  try {
    const prefix = part(postId)
    for (let index = 0; index < (storage?.length ?? 0); index++) {
      const key = storage!.key(index)
      if (!key?.startsWith(prefix)) continue
      const edit = parse(storage!.getItem(key))
      if (edit && (!newest || (edit.savedAt ?? 0) > (newest.edit.savedAt ?? 0)))
        newest = { tab: key.slice(prefix.length), edit }
    }
  } catch {
    // Without storage nothing waits.
  }
  return newest
}

export function keepPostEdit(storage: Storage | undefined, edit: LocalPostEdit, tab: string): void {
  try {
    storage?.setItem(postEditKey(edit.postId, tab), JSON.stringify({ ...edit, savedAt: Date.now() }))
  } catch {
    // Without storage (or when it is full) the edit is only in the editor until it is saved.
  }
}

export function forgetPostEdit(storage: Storage | undefined, postId: string, tab: string): void {
  try {
    storage?.removeItem(postEditKey(postId, tab))
  } catch {
    // Nothing to forget without storage.
  }
}

type TextData = { text?: unknown; items?: unknown; caption?: unknown; content?: unknown }

function itemTexts(items: unknown): string[] {
  if (!Array.isArray(items)) return []
  return items.flatMap((item) =>
    typeof item === 'string'
      ? [plainText(item)]
      : item && typeof item === 'object'
        ? [
            ...(typeof (item as TextData).content === 'string'
              ? [plainText((item as TextData).content as string)]
              : []),
            ...itemTexts((item as TextData).items),
          ]
        : [],
  )
}

/**
 * The text of an edit as plain lines, for the author to copy when it could not be saved (a conflict): the title, then
 * the text, list items and captions of the blocks. Pictures, embeds and polls have no text of their own and are left out.
 */
export function editText(title: string, body: PostDocument): string {
  const lines = (body.blocks ?? []).flatMap((block) => {
    const data = (block.data ?? {}) as TextData
    return [
      ...(typeof data.text === 'string' ? [plainText(data.text)] : []),
      ...itemTexts(data.items),
      ...(typeof data.caption === 'string' ? [plainText(data.caption)] : []),
    ]
  })
  return [title.trim(), ...lines].filter((line) => line.trim() !== '').join('\n\n')
}
