// The browser's copy of a post draft (E05-22, ADR-0131): what the editor has not yet saved on the server waits in
// localStorage, so a closed tab, a lost network or a guest's sign-in does not lose the text. Every open editor keeps
// its own record (`posts.draft.<draft>:<editor>`, `new` for a post the server has not seen yet), so two tabs of one
// draft never overwrite each other's copy. A record is gone once the server keeps the same text. Opening a draft
// finds the records of every editor: one comes back into the editor, the others become separate drafts.
import { isEmptyDocument, type PostDocument } from '../editor/document'
import type { CommentPolicy } from '../api/posts'

export const postDraftPrefix = 'posts.draft'

/** What the editor keeps of a draft in the browser. */
export interface LocalPostDraft {
  /** The server's draft the text belongs to; `null` for a post the server has not seen yet. */
  draftId: string | null
  /** The revision of the server's draft the text was written from (ADR-0131); `null` for a new post. */
  revision: number | null
  title: string
  topicId: string | null
  body: PostDocument
  /** The cover's file (E05-24, ADR-0150); missing in a record written before covers. */
  cover?: string | null
  /** Who may comment (E05-24, ADR-0150); missing in a record written before the choice. */
  comments?: CommentPolicy
  /** Whether search engines are asked not to index it (ADR-0228); missing in a record written before the choice. */
  noIndex?: boolean
  /** When the record was written, ms since the epoch: the newest one wins when several wait. */
  savedAt?: number
}

/** A record found in the browser with the editor (`tab`) that wrote it. */
export interface StoredPostDraft {
  tab: string
  draft: LocalPostDraft
}

/** A key of its own for an editor being opened: a tab, a tab duplicated or reloaded never shares another's record. */
export function newPostDraftTab(): string {
  try {
    if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  } catch {
    // Outside a secure context there is no randomUUID.
  }
  return `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 10)}`
}

const draftPart = (draftId: string | null) => `${postDraftPrefix}.${draftId ?? 'new'}:`

/** Where the editor `tab` keeps its record of the draft `draftId` (or of the new post). */
export function postDraftKey(draftId: string | null, tab: string): string {
  return `${draftPart(draftId)}${tab}`
}

function parse(raw: string | null | undefined): LocalPostDraft | null {
  if (!raw) return null
  try {
    const draft = JSON.parse(raw) as LocalPostDraft
    return draft && typeof draft === 'object' && draft.body && Array.isArray(draft.body.blocks) ? draft : null
  } catch {
    return null
  }
}

export function readPostDraft(
  storage: Storage | undefined,
  draftId: string | null,
  tab: string,
): LocalPostDraft | null {
  try {
    return parse(storage?.getItem(postDraftKey(draftId, tab)))
  } catch {
    return null
  }
}

/** Every record of the draft `draftId` the browser keeps, whichever editor wrote it; the newest first. */
export function listPostDrafts(storage: Storage | undefined, draftId: string | null): StoredPostDraft[] {
  const found: StoredPostDraft[] = []
  try {
    const part = draftPart(draftId)
    for (let index = 0; index < (storage?.length ?? 0); index++) {
      const key = storage!.key(index)
      if (!key?.startsWith(part)) continue
      const draft = parse(storage!.getItem(key))
      if (draft) found.push({ tab: key.slice(part.length), draft })
    }
  } catch {
    // Without storage nothing waits.
  }
  return found.sort((a, b) => (b.draft.savedAt ?? 0) - (a.draft.savedAt ?? 0))
}

/**
 * What the browser kept of the draft `draftId` when it opens at the server's `revision` (`null`: the server does not
 * have it, or a new post): the newest record written from that revision comes back into the editor (the newest of
 * all when none was), and the others with text are to be kept as separate drafts. A title alone stays where it is.
 */
export function recoverPostDrafts(
  storage: Storage | undefined,
  draftId: string | null,
  revision: number | null,
): { restored: StoredPostDraft | null; apart: StoredPostDraft[] } {
  const all = listPostDrafts(storage, draftId)
  const restored =
    (revision === null ? undefined : all.find((record) => record.draft.revision === revision)) ??
    all[0] ??
    null
  const apart = all.filter((record) => record !== restored && !isEmptyDocument(record.draft.body))
  return { restored, apart }
}

export function savePostDraft(storage: Storage | undefined, draft: LocalPostDraft, tab: string): void {
  try {
    storage?.setItem(postDraftKey(draft.draftId, tab), JSON.stringify({ ...draft, savedAt: Date.now() }))
  } catch {
    // Without storage (or when it is full) the editor still saves on the server; only the browser's copy is missing.
  }
}

/**
 * Forgets every record of the draft `draftId`, whichever editor wrote it: the draft was deleted in the section
 * «Черновики» (E04-11, ADR-0132), so no editor brings its text back as a new draft.
 */
export function forgetAllPostDrafts(storage: Storage | undefined, draftId: string): void {
  try {
    const part = draftPart(draftId)
    const keys: string[] = []
    for (let index = 0; index < (storage?.length ?? 0); index++) {
      const key = storage!.key(index)
      if (key?.startsWith(part)) keys.push(key)
    }
    keys.forEach((key) => storage!.removeItem(key))
  } catch {
    // Nothing to forget without storage.
  }
}

export function forgetPostDraft(storage: Storage | undefined, draftId: string | null, tab: string): void {
  try {
    storage?.removeItem(postDraftKey(draftId, tab))
  } catch {
    // Nothing to forget without storage.
  }
}
