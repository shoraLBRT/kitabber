// Writing a comment from the browser (E09-03, ADR-0056): the browser sends the post, the text, the comment replied
// to and the uploaded attachments (E09-10, ADR-0139) here, the server sends it on to POST /posts/{postId}/comments with
// the person's access token (it never leaves the server, ADR-0018). The answer is the form's outcome (the kept
// comment, the server's reason, signed out), not the API's. The API checks the attachments; here they are only shaped.
import { sendComment, type CommentAttachmentInput, type CommentSend } from '~/api/comments'

const text = (value: unknown) => (typeof value === 'string' ? value : '')
const size = (value: unknown) => (typeof value === 'number' && Number.isFinite(value) ? value : undefined)

// More than the server takes is passed on, so it answers with its own reason; a hundred keeps the request small.
function attachmentsOf(value: unknown): CommentAttachmentInput[] {
  if (!Array.isArray(value)) return []
  return value.slice(0, 100).flatMap((item: Record<string, unknown> | null) => {
    const media = text(item?.media)
    return media === '' ? [] : [{ media, width: size(item?.width), height: size(item?.height) }]
  })
}

export default defineEventHandler(async (event): Promise<CommentSend> => {
  setResponseHeader(event, 'cache-control', 'no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const postId = text(body.postId)
  if (postId === '') throw createError({ statusCode: 400, message: 'The post is missing' })
  const parentId = text(body.parentId) || null
  return sendComment(ownApiClient(event), postId, text(body.text), parentId, attachmentsOf(body.attachments))
})
