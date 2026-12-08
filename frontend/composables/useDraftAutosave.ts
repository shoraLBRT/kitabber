// Autosave of the post being written (E05-22, FR-EDITOR, ADR-0131). Every change goes at once to the browser's copy
// (utils/post-draft.ts) and, a moment after the writing pauses (and at least every few seconds while it goes on), to
// the server as a draft naming the revision it was written from. The server's draft is made only once there is text
// in the blocks. When the draft moved on in another tab (or was published there), the server refuses the save and the
// text here becomes a separate draft: both versions stay, and the editor says so (`forkedFrom`). Without the network
// or the sign-in the text waits in the browser and is sent again later; nothing is overwritten unseen.
import { readonly, ref } from 'vue'
import type { DraftSaveInput, DraftSaveOutcome } from '../api/drafts'
import type { CommentPolicy } from '../api/posts'
import { isEmptyDocument, type PostDocument } from '../editor/document'
import { forgetPostDraft, savePostDraft } from '../utils/post-draft'

/**
 * What the editor writes: the title as typed, the topic (`null` for «Без темы»), the blocks and the settings of
 * publishing (E05-24, ADR-0150) — the cover's file, who may comment and whether search engines may index it
 * (ADR-0228).
 */
export interface DraftContent {
  title: string
  topicId: string | null
  body: PostDocument
  cover?: string | null
  comments?: CommentPolicy
  noIndex?: boolean
}

/**
 * `idle` — nothing to save yet; `saving`; `saved` — the server keeps the text; `local` — kept in the browser only
 * (a guest); `failed` — the server did not take it, the browser keeps it and it is sent again.
 */
export type AutosaveState = 'idle' | 'saving' | 'saved' | 'local' | 'failed'

export interface AutosaveOptions {
  save: (input: DraftSaveInput) => Promise<DraftSaveOutcome>
  storage: Storage | undefined
  /** This editor's own record in the browser (utils/post-draft.ts): another tab of the draft keeps its own. */
  tab: string
  /** The server's draft the editor opened, with its revision and blog; nothing for a new post. */
  draft?: { id: string; revision: number; blogId: string } | null
  /** A pause in the writing before the save, ms. */
  delay?: number
  /** The longest a change waits while the writing goes on, ms. */
  maxWait?: number
  /** How long a failed save waits before it is tried again, ms. */
  retry?: number
  /** The draft the text is saved in now: the first save, or a separate draft after a conflict. */
  onDraft?: (draftId: string) => void
}

export const autosaveDelay = 1500
export const autosaveMaxWait = 5000
export const autosaveRetry = 10_000

export function useDraftAutosave(options: AutosaveOptions) {
  const delay = options.delay ?? autosaveDelay
  const maxWait = options.maxWait ?? autosaveMaxWait
  const state = ref<AutosaveState>('idle')
  /** The draft the other tab kept, once the text here became a separate draft. */
  const forkedFrom = ref<string | null>(null)

  let draftId = options.draft?.id ?? null
  let revision = options.draft?.revision ?? null
  /** The blog the server's draft is in, to tell a move to «Без темы» from staying there. */
  let blogId = options.draft?.blogId ?? null
  let pending: DraftContent | null = null
  let waitingSince: number | null = null
  let timer: ReturnType<typeof setTimeout> | undefined
  let running: Promise<void> | null = null
  let stopped = false

  const keepLocally = (content: DraftContent) =>
    savePostDraft(options.storage, { draftId, revision, ...content }, options.tab)

  function schedule(wait?: number) {
    clearTimeout(timer)
    const now = Date.now()
    waitingSince ??= now
    const next = wait ?? Math.max(0, Math.min(delay, waitingSince + maxWait - now))
    timer = setTimeout(() => void flush(), next)
  }

  /** The text changed: the browser keeps it now, the server a moment later. */
  function change(content: DraftContent) {
    if (stopped) return
    pending = content
    if (!draftId && content.title.trim() === '' && isEmptyDocument(content.body))
      forgetPostDraft(options.storage, null, options.tab)
    else keepLocally(content)
    schedule()
  }

  const inputOf = (content: DraftContent, id: string | null, base: number | null): DraftSaveInput => ({
    draftId: id,
    revision: base,
    title: content.title.trim() || null,
    blogId: content.topicId,
    toOwnBlog: id !== null && content.topicId === null && blogId !== null,
    body: content.body,
    cover: content.cover ?? null,
    comments: content.comments,
    noIndex: content.noIndex,
  })

  /** A text that lost to another version becomes a draft of its own; the other version stays as it is. */
  const saveApart = (content: DraftContent) => options.save(inputOf(content, null, null))

  async function run(content: DraftContent) {
    // The server keeps a draft once there is text: a title alone waits in the browser.
    if (!draftId && isEmptyDocument(content.body)) return
    state.value = 'saving'
    const from = draftId
    let outcome = await options.save(inputOf(content, draftId, revision))
    if (outcome.status === 'conflict' && from) {
      // The other tab's version stays as it is; this one becomes a draft of its own.
      outcome = await saveApart(content)
      if (outcome.status === 'saved') forkedFrom.value = from
    }
    if (stopped) return
    if (outcome.status !== 'saved') {
      state.value = outcome.status === 'unauthorized' ? 'local' : 'failed'
      pending ??= content
      if (outcome.status === 'error' || outcome.status === 'conflict')
        schedule(options.retry ?? autosaveRetry)
      return
    }
    if (outcome.draftId !== draftId) {
      forgetPostDraft(options.storage, draftId, options.tab)
      draftId = outcome.draftId
      options.onDraft?.(draftId)
    }
    revision = outcome.revision
    blogId = outcome.blogId
    if (pending) keepLocally(pending)
    else forgetPostDraft(options.storage, draftId, options.tab)
    state.value = 'saved'
  }

  /** Saves what is waiting now; resolves once the server answered (or nothing was waiting). */
  async function flush(): Promise<void> {
    clearTimeout(timer)
    waitingSince = null
    while (running) await running
    if (stopped || !pending) return
    const content = pending
    pending = null
    running = run(content)
    try {
      await running
    } finally {
      running = null
    }
  }

  /** A save made elsewhere (publishing) moved the draft on. */
  function adopt(id: string, nextRevision: number | null) {
    if (id !== draftId) {
      forgetPostDraft(options.storage, draftId, options.tab)
      draftId = id
      options.onDraft?.(id)
    }
    if (nextRevision !== null) revision = nextRevision
  }

  /** The post is published: nothing more is saved and the browser's copy goes. */
  function stop() {
    stopped = true
    clearTimeout(timer)
    pending = null
    forgetPostDraft(options.storage, draftId, options.tab)
  }

  /** The editor closes: the timer goes, what waits stays in the browser and is tried once more. */
  function dispose() {
    clearTimeout(timer)
    if (pending && !stopped) void flush()
  }

  return {
    state: readonly(state),
    forkedFrom: readonly(forkedFrom),
    change,
    flush,
    saveApart,
    adopt,
    stop,
    dispose,
    draftId: () => draftId,
    revision: () => revision,
  }
}
