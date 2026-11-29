// The browser's copy of a post draft (E05-22, ADR-0131): what the editor has not yet saved on the server waits in
// localStorage, one record per draft (`new` for a post the server has not seen yet), so a closed tab, a lost network
// or a guest's sign-in does not lose the text. The record is gone once the server keeps the same text.
import type { PostDocument } from '../editor/document'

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
}

/** Where the record of the draft `draftId` (or of the new post) lives. */
export function postDraftKey(draftId: string | null): string {
  return `${postDraftPrefix}.${draftId ?? 'new'}`
}

export function readPostDraft(storage: Storage | undefined, draftId: string | null): LocalPostDraft | null {
  try {
    const raw = storage?.getItem(postDraftKey(draftId))
    if (!raw) return null
    const draft = JSON.parse(raw) as LocalPostDraft
    return draft && typeof draft === 'object' && draft.body && Array.isArray(draft.body.blocks) ? draft : null
  } catch {
    return null
  }
}

export function savePostDraft(storage: Storage | undefined, draft: LocalPostDraft): void {
  try {
    storage?.setItem(postDraftKey(draft.draftId), JSON.stringify(draft))
  } catch {
    // Without storage (or when it is full) the editor still saves on the server; only the browser's copy is missing.
  }
}

export function forgetPostDraft(storage: Storage | undefined, draftId: string | null): void {
  try {
    storage?.removeItem(postDraftKey(draftId))
  } catch {
    // Nothing to forget without storage.
  }
}
