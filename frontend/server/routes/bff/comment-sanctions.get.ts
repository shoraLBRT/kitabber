// Whether the person moderates the comments of a post, and the sanctions on them they may lift (E15-04b, ADR-0225), read
// with their access token (ADR-0018). A guest moderates nothing.
import { loadCommentSanctions, noCommentSanctions, type CommentSanctions } from '~/api/comment-moderation'

export default defineEventHandler(async (event): Promise<CommentSanctions> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const postId = getQuery(event).postId
  if (typeof postId !== 'string' || postId === '')
    throw createError({ statusCode: 400, message: 'The post is missing' })
  if (!event.context.auth) return noCommentSanctions
  return loadCommentSanctions(ownApiClient(event), postId)
})
