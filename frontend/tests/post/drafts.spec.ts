import { describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import { loadDraft, saveDraft, type DraftSaveInput } from '../../api/drafts'

// Drafts with autosave (E05-22, ADR-0131): the first save makes the draft, the next ones name the revision, and a
// draft that moved on since (another tab, a publication) is a conflict, not an overwrite.
const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
const blogId = '0195f3a0-0000-7000-8000-0000000000b4'
const ownBlogId = '0195f3a0-0000-7000-8000-0000000000b1'
const body = { version: 1, blocks: [{ id: 'b1', type: 'paragraph' as const, data: { text: 'Текст' } }] }
const view = {
  id: draftId,
  blogId,
  title: 'Черновик',
  body,
  status: 'draft',
  revision: 4,
  repostOfPostId: null,
}
const input: DraftSaveInput = { draftId: null, revision: null, title: 'Черновик', blogId, body }

type Answer = [status: number, body: unknown]

function clientAnswering(...answers: Answer[]) {
  const fetch = vi.fn(async (request: Request) => {
    void request
    const [status, answer] = answers.shift() ?? [500, {}]
    return new Response(JSON.stringify(answer), { status, headers: { 'content-type': 'application/json' } })
  })
  return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
}

const sent = async (request: Request) => [
  `${request.method} ${new URL(request.url).pathname}`,
  request.method === 'GET' ? null : await request.clone().json(),
]

describe('saveDraft', () => {
  it('makes the draft the first time and names the revision the next time', async () => {
    const { client, fetch } = clientAnswering(
      [201, { ...view, revision: 1 }],
      [200, { ...view, revision: 2 }],
    )

    expect(await saveDraft(client, input)).toEqual({ status: 'saved', draftId, revision: 1, blogId })
    expect(await saveDraft(client, { ...input, draftId, revision: 1, noIndex: true })).toEqual({
      status: 'saved',
      draftId,
      revision: 2,
      blogId,
    })

    expect(await sent(fetch.mock.calls[0]![0])).toEqual([
      'POST /api/v1/posts',
      { title: 'Черновик', blogId, body, cover: null },
    ])
    expect(await sent(fetch.mock.calls[1]![0])).toEqual([
      `PUT /api/v1/posts/${draftId}`,
      { title: 'Черновик', blogId, body, cover: null, noIndex: true, expectedRevision: 1 },
    ])
  })

  it('tells a draft changed elsewhere, a published one and a gone one as a conflict', async () => {
    const changed = { ...input, draftId, revision: 1 }
    expect(
      await saveDraft(clientAnswering([409, { code: 'posts.revision_conflict' }]).client, changed),
    ).toEqual({
      status: 'conflict',
    })
    expect(await saveDraft(clientAnswering([404, {}]).client, changed)).toEqual({ status: 'conflict' })
    expect(await saveDraft(clientAnswering([200, { ...view, status: 'published' }]).client, changed)).toEqual(
      {
        status: 'conflict',
      },
    )
  })

  it('tells a lost session, a refused body and a failure apart', async () => {
    expect(await saveDraft(clientAnswering([401, {}]).client, input)).toEqual({ status: 'unauthorized' })
    expect(await saveDraft(clientAnswering([400, { errors: {} }]).client, input)).toEqual({
      status: 'invalid',
    })
    expect(await saveDraft(clientAnswering([500, {}]).client, input)).toEqual({ status: 'error' })
  })

  it('moves a draft to «Без темы» by naming the own blog', async () => {
    const { client, fetch } = clientAnswering([200, { id: ownBlogId }], [200, { ...view, blogId: ownBlogId }])

    await saveDraft(client, { ...input, draftId, revision: 4, blogId: null, toOwnBlog: true })

    expect(await sent(fetch.mock.calls[1]![0])).toEqual([
      `PUT /api/v1/posts/${draftId}`,
      { title: 'Черновик', blogId: ownBlogId, body, cover: null, expectedRevision: 4 },
    ])
  })
})

describe('loadDraft', () => {
  it('gives the text and the revision of the own draft; a published post or a missing one is missing', async () => {
    expect(await loadDraft(clientAnswering([200, view]).client, draftId)).toEqual({
      status: 'found',
      draft: {
        id: draftId,
        revision: 4,
        title: 'Черновик',
        blogId,
        body,
        cover: null,
        comments: 'everyone',
        noIndex: false,
      },
    })
    expect(await loadDraft(clientAnswering([200, { ...view, status: 'published' }]).client, draftId)).toEqual(
      {
        status: 'missing',
      },
    )
    expect(await loadDraft(clientAnswering([404, {}]).client, draftId)).toEqual({ status: 'missing' })
    expect(await loadDraft(clientAnswering([500, {}]).client, draftId)).toEqual({ status: 'error' })
  })
})
