// «Сохранить» of a published post in the editor (E07-16, ADR-0157): the browser sends the text, the settings of
// publishing and the revision it was written from here, and the server saves it with the person's access token (it
// never leaves the server, ADR-0018). The answer is the editor's outcome (saved with the post's address, a conflict
// with another tab, the fields the checks of publishing refused), not the API's.
import type { PostDocument } from '~/editor/document'
import { commentPolicies } from '~/api/posts'
import { savePostEdit } from '~/api/post-edit'

const text = (value: unknown) => (typeof value === 'string' && value !== '' ? value : null)

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const postId = text(body.postId)
  const blogId = text(body.blogId)
  const revision = body.revision
  if (!postId || !blogId || typeof revision !== 'number' || !Number.isInteger(revision))
    throw createError({ statusCode: 400, message: 'The edit is incomplete' })
  return savePostEdit(ownApiClient(event), {
    postId,
    revision,
    title: text(body.title),
    blogId,
    body: body.body as PostDocument,
    cover: text(body.cover),
    comments: commentPolicies.find((policy) => policy === body.comments),
    noIndex: typeof body.noIndex === 'boolean' ? body.noIndex : undefined,
  })
})
