import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { DraftSaveInput, DraftSaveOutcome } from '../../api/drafts'
import { useDraftAutosave, type DraftContent } from '../../composables/useDraftAutosave'
import type { PostDocument } from '../../editor/document'
import { postDraftKey, readPostDraft } from '../../utils/post-draft'

// Drafts with autosave (E05-22, ADR-0131): the browser keeps every change at once, the server a moment after the
// writing pauses (and every few seconds while it goes on), naming the revision the text was written from. A draft
// changed in another tab is not overwritten: the text here becomes a separate draft. Time is Vitest's fake timers.
const doc = (text: string): PostDocument => ({
  version: 1,
  blocks: [{ id: 'b1', type: 'paragraph', data: { text } }],
})
const content = (text: string, title = ''): DraftContent => ({ title, topicId: null, body: doc(text) })
const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
const otherId = '0195f3a0-0000-7000-8000-0000000000d2'
const blogId = '0195f3a0-0000-7000-8000-0000000000b1'
const tab = 'tab-1'

const saved = (id = draftId, revision = 1): DraftSaveOutcome => ({
  status: 'saved',
  draftId: id,
  revision,
  blogId,
})

function saving(...answers: DraftSaveOutcome[]) {
  return vi.fn(async (input: DraftSaveInput): Promise<DraftSaveOutcome> => {
    void input
    return answers.shift() ?? { status: 'error' }
  })
}

beforeEach(() => {
  vi.useFakeTimers()
  localStorage.clear()
})

afterEach(() => {
  vi.useRealTimers()
})

describe('useDraftAutosave', () => {
  it('keeps the text in the browser at once and on the server once the writing pauses', async () => {
    const save = saving(saved(draftId, 1), saved(draftId, 2))
    const onDraft = vi.fn()
    const autosave = useDraftAutosave({ save, storage: localStorage, tab, onDraft })

    autosave.change(content('Нача'))
    expect(readPostDraft(localStorage, null, tab)?.body).toEqual(doc('Нача'))
    await vi.advanceTimersByTimeAsync(1000)
    autosave.change(content('Начало'))
    await vi.advanceTimersByTimeAsync(1000)
    expect(save).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(500)

    expect(save).toHaveBeenCalledTimes(1)
    expect(save.mock.calls[0]![0]).toMatchObject({ draftId: null, revision: null, body: doc('Начало') })
    expect(onDraft).toHaveBeenCalledWith(draftId)
    expect(autosave.state.value).toBe('saved')
    // The server keeps the text: the browser's copy is gone.
    expect(localStorage.getItem(postDraftKey(null, tab))).toBeNull()
    expect(localStorage.getItem(postDraftKey(draftId, tab))).toBeNull()

    autosave.change(content('Начало и продолжение'))
    expect(readPostDraft(localStorage, draftId, tab)).toMatchObject({ draftId, revision: 1 })
    await vi.advanceTimersByTimeAsync(1500)
    expect(save.mock.calls[1]![0]).toMatchObject({ draftId, revision: 1, body: doc('Начало и продолжение') })
  })

  it('saves at least every few seconds while the writing goes on', async () => {
    const save = saving(saved())
    const autosave = useDraftAutosave({ save, storage: localStorage, tab })

    for (let i = 1; i <= 6; i++) {
      autosave.change(content('Текст'.repeat(i)))
      await vi.advanceTimersByTimeAsync(1000)
    }

    expect(save).toHaveBeenCalledTimes(1)
  })

  it('keeps a title without text in the browser only', async () => {
    const save = saving()
    const autosave = useDraftAutosave({ save, storage: localStorage, tab })

    autosave.change({ title: 'Только заголовок', topicId: null, body: { version: 1, blocks: [] } })
    await vi.advanceTimersByTimeAsync(5000)

    expect(save).not.toHaveBeenCalled()
    expect(readPostDraft(localStorage, null, tab)?.title).toBe('Только заголовок')
  })

  it('keeps the text in the browser when the server is unavailable and sends it again later', async () => {
    const save = saving({ status: 'error' }, saved())
    const autosave = useDraftAutosave({ save, storage: localStorage, tab })

    autosave.change(content('Без сети'))
    await vi.advanceTimersByTimeAsync(1500)
    expect(autosave.state.value).toBe('failed')
    expect(readPostDraft(localStorage, null, tab)?.body).toEqual(doc('Без сети'))

    await vi.advanceTimersByTimeAsync(10_000)
    expect(save).toHaveBeenCalledTimes(2)
    expect(autosave.state.value).toBe('saved')
    expect(localStorage.getItem(postDraftKey(null, tab))).toBeNull()
  })

  it("keeps a guest's text in the browser", async () => {
    const autosave = useDraftAutosave({
      save: saving({ status: 'unauthorized' }),
      storage: localStorage,
      tab,
    })

    autosave.change(content('Гость пишет'))
    await vi.advanceTimersByTimeAsync(1500)

    expect(autosave.state.value).toBe('local')
    expect(readPostDraft(localStorage, null, tab)?.body).toEqual(doc('Гость пишет'))
  })

  it('saves the text as a separate draft when another tab changed the draft: both versions stay', async () => {
    const save = saving({ status: 'conflict' }, saved(otherId, 1))
    const onDraft = vi.fn()
    const autosave = useDraftAutosave({
      save,
      storage: localStorage,
      tab,
      draft: { id: draftId, revision: 3, blogId },
      onDraft,
    })

    autosave.change(content('Моя версия'))
    await autosave.flush()

    expect(save.mock.calls.map(([input]) => [input.draftId, input.revision])).toEqual([
      [draftId, 3],
      [null, null],
    ])
    expect(save.mock.calls[1]![0].body).toEqual(doc('Моя версия'))
    expect(autosave.forkedFrom.value).toBe(draftId)
    expect(autosave.draftId()).toBe(otherId)
    expect(onDraft).toHaveBeenCalledWith(otherId)
    expect(localStorage.getItem(postDraftKey(draftId, tab))).toBeNull()
  })

  it('moves a draft from its topic to «Без темы» by naming the own blog', async () => {
    const save = saving(saved(draftId, 2))
    const autosave = useDraftAutosave({
      save,
      storage: localStorage,
      tab,
      draft: { id: draftId, revision: 1, blogId: 'topic' },
    })

    autosave.change(content('В свой блог'))
    await autosave.flush()

    expect(save.mock.calls[0]![0]).toMatchObject({ blogId: null, toOwnBlog: true })
  })

  it('saves nothing more once the post is published and forgets the copy', async () => {
    const save = saving()
    const autosave = useDraftAutosave({
      save,
      storage: localStorage,
      tab,
      draft: { id: draftId, revision: 1, blogId },
    })

    autosave.change(content('Опубликовано'))
    autosave.stop()
    await vi.advanceTimersByTimeAsync(5000)

    expect(save).not.toHaveBeenCalled()
    expect(localStorage.getItem(postDraftKey(draftId, tab))).toBeNull()
  })
})
