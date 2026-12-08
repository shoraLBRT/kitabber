import { describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import { loadPostForEdit, postEditorPath, savePostEdit, type PostEditInput } from '../../api/post-edit'
import { editText } from '../../utils/post-edit'

// Editing a published post (E07-16, ADR-0157): the editor opens only the reader's own published post, «Сохранить» is
// one PUT naming the revision, and a post that moved on since is a conflict, not an overwrite.
const postId = '0195f3a0-0000-7000-8000-0000000000e1'
const blogId = '0195f3a0-0000-7000-8000-0000000000b1'
const author = '0195f3a0-0000-7000-8000-0000000000a1'
const body = { version: 1, blocks: [{ id: 'b1', type: 'paragraph' as const, data: { text: 'Текст' } }] }
const view = {
  id: postId,
  blogId,
  authorAccountId: author,
  title: 'Коты',
  slug: 'koty',
  body,
  status: 'published',
  revision: 4,
  repostOfPostId: null,
  comments: 'everyone',
  cover: null,
  mentions: [],
}
const blog = { id: blogId, nickname: 'anna', type: 'personal' }
const input: PostEditInput = {
  postId,
  revision: 4,
  title: 'Коты',
  blogId,
  body,
  cover: null,
  comments: 'everyone',
  noIndex: true,
}

type Answer = [status: number, body: unknown]

function clientAnswering(...answers: Answer[]) {
  const fetch = vi.fn(async (request: Request) => {
    void request
    const [status, answer] = answers.shift() ?? [500, {}]
    return new Response(JSON.stringify(answer), { status, headers: { 'content-type': 'application/json' } })
  })
  return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
}

describe('loadPostForEdit', () => {
  it('opens the author’s own published post with its revision and address', async () => {
    const { client } = clientAnswering([200, view], [200, blog])
    const found = await loadPostForEdit(client, postId, author)
    expect(found).toMatchObject({
      status: 'found',
      post: { id: postId, revision: 4, title: 'Коты', blogId, path: `/u/anna/${postId}-koty` },
    })
  })

  it('does not open someone else’s post, a draft or a repost', async () => {
    expect(await loadPostForEdit(clientAnswering([200, view], [200, blog]).client, postId, blogId)).toEqual({
      status: 'missing',
    })
    expect(await loadPostForEdit(clientAnswering([200, view], [200, blog]).client, postId, null)).toEqual({
      status: 'missing',
    })
    const draft = { ...view, status: 'draft' }
    expect(await loadPostForEdit(clientAnswering([200, draft], [200, blog]).client, postId, author)).toEqual({
      status: 'missing',
    })
    const repost = { ...view, repostOfPostId: blogId }
    expect(await loadPostForEdit(clientAnswering([200, repost], [200, blog]).client, postId, author)).toEqual(
      {
        status: 'missing',
      },
    )
    expect(await loadPostForEdit(clientAnswering([404, {}]).client, postId, author)).toEqual({
      status: 'missing',
    })
    expect(await loadPostForEdit(clientAnswering([500, {}]).client, postId, author)).toEqual({
      status: 'error',
    })
  })
})

describe('savePostEdit', () => {
  it('sends one PUT naming the revision and answers with the post’s address', async () => {
    const { client, fetch } = clientAnswering([200, { ...view, revision: 5 }], [200, blog])
    expect(await savePostEdit(client, input)).toEqual({ status: 'saved', path: `/u/anna/${postId}-koty` })
    const request = fetch.mock.calls[0]![0] as Request
    expect(`${request.method} ${new URL(request.url).pathname}`).toBe(`PUT /api/v1/posts/${postId}`)
    expect(await request.clone().json()).toMatchObject({
      expectedRevision: 4,
      blogId,
      title: 'Коты',
      noIndex: true,
    })
  })

  it('is a conflict when the post moved on, a field error when the checks refuse it', async () => {
    expect(
      await savePostEdit(clientAnswering([409, { code: 'posts.revision_conflict' }]).client, input),
    ).toEqual({
      status: 'conflict',
    })
    expect(await savePostEdit(clientAnswering([404, {}]).client, input)).toEqual({ status: 'conflict' })
    expect(
      await savePostEdit(clientAnswering([400, { errors: { title: ['Слишком длинный.'] } }]).client, input),
    ).toEqual({ status: 'invalid', errors: { title: 'Слишком длинный.' } })
    expect(await savePostEdit(clientAnswering([401, {}]).client, input)).toEqual({ status: 'unauthorized' })
    expect(await savePostEdit(clientAnswering([500, {}]).client, input)).toEqual({ status: 'error' })
    // The antispam's refusal of the edit (ADR-0179): the server's neutral message.
    expect(
      await savePostEdit(
        clientAnswering([422, { code: 'moderation.spam_rejected', detail: 'Публикация отклонена.' }]).client,
        input,
      ),
    ).toEqual({ status: 'refused', message: 'Публикация отклонена.' })
  })

  it('leads to the editor of a published post by its own address', () => {
    expect(postEditorPath(postId)).toBe(`/write?post=${postId}`)
  })
})

describe('editText', () => {
  it('gives the title and the text of the blocks as plain lines', () => {
    expect(
      editText(' Коты ', {
        version: 1,
        blocks: [
          { id: 'a', type: 'paragraph', data: { text: 'Коты <b>спят</b>.' } },
          { id: 'b', type: 'list', data: { style: 'unordered', items: ['Раз', 'Два'], levels: [0, 0] } },
          { id: 'c', type: 'delimiter', data: {} },
        ],
      } as never),
    ).toBe('Коты\n\nКоты спят.\n\nРаз\n\nДва')
  })
})
