// Deleting a comment with every reply under it (E09-13, ADR-0184): the post's author asks here, and the server deletes
// the thread with the person's access token (it never leaves the server, ADR-0018). The API's refusal comes back with
// its status: 401, 403 or 404.
import { deleteCommentThread } from '~/api/comments'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const id = getQuery(event).id
  if (typeof id !== 'string' || id === '')
    throw createError({ statusCode: 400, message: 'The comment is missing' })
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Signed out' })
  const status = await deleteCommentThread(ownApiClient(event), id)
  if (status === 0 || status >= 300)
    throw createError({ statusCode: status || 502, message: 'The thread was not deleted' })
  setResponseStatus(event, 204)
  return null
})
