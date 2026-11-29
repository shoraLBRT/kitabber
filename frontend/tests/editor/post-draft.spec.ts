import { beforeEach, describe, expect, it } from 'vitest'
import type { PostDocument } from '../../editor/document'
import {
  forgetPostDraft,
  listPostDrafts,
  newPostDraftTab,
  postDraftKey,
  readPostDraft,
  recoverPostDrafts,
  savePostDraft,
  type LocalPostDraft,
} from '../../utils/post-draft'

// The browser's copy of a draft (E05-22, ADR-0131): every editor keeps its own record, so two tabs of one draft never
// overwrite each other, and opening the draft finds the records of every tab.
const doc = (text: string): PostDocument => ({
  version: 1,
  blocks: text ? [{ id: 'b1', type: 'paragraph', data: { text } }] : [],
})
const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
const local = (text: string, revision: number | null, savedAt: number): LocalPostDraft => ({
  draftId,
  revision,
  title: '',
  topicId: null,
  body: doc(text),
  savedAt,
})
const put = (tab: string, draft: LocalPostDraft) =>
  localStorage.setItem(postDraftKey(draft.draftId, tab), JSON.stringify(draft))

beforeEach(() => localStorage.clear())

describe('post-draft', () => {
  it('gives every editor a key of its own', () => {
    expect(newPostDraftTab()).not.toBe(newPostDraftTab())
  })

  it('keeps the records of two tabs of one draft side by side', () => {
    savePostDraft(localStorage, local('Первая', 1, 0), 'a')
    savePostDraft(localStorage, local('Вторая', 1, 0), 'b')

    expect(readPostDraft(localStorage, draftId, 'a')?.body).toEqual(doc('Первая'))
    expect(readPostDraft(localStorage, draftId, 'b')?.body).toEqual(doc('Вторая'))
    expect(
      listPostDrafts(localStorage, draftId)
        .map((record) => record.tab)
        .sort(),
    ).toEqual(['a', 'b'])
    expect(listPostDrafts(localStorage, null)).toEqual([])

    forgetPostDraft(localStorage, draftId, 'a')
    expect(listPostDrafts(localStorage, draftId).map((record) => record.tab)).toEqual(['b'])
  })

  it('brings back the newest record written from the server revision and keeps the others apart', () => {
    put('old', local('Старая', 2, 1000))
    put('fresh', local('Свежая', 2, 3000))
    put('stale', local('От прошлой ревизии', 1, 5000))
    put('title', { ...local('', 2, 500), title: 'Только заголовок' })

    const { restored, apart } = recoverPostDrafts(localStorage, draftId, 2)

    expect(restored?.tab).toBe('fresh')
    expect(apart.map((record) => record.tab)).toEqual(['stale', 'old'])
  })

  it('brings back the newest record when none was written from the server revision', () => {
    put('a', local('Первая', 1, 1000))
    put('b', local('Вторая', 1, 2000))

    const { restored, apart } = recoverPostDrafts(localStorage, draftId, 4)

    expect(restored?.tab).toBe('b')
    expect(apart.map((record) => record.tab)).toEqual(['a'])
    expect(recoverPostDrafts(localStorage, null, null)).toEqual({ restored: null, apart: [] })
  })
})
