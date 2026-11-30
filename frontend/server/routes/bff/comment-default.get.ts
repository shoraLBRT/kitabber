// «Кто может комментировать по умолчанию» of the own blog for the settings and the editor (E09-14, ADR-0166): the server
// asks the API for /profiles/me/comments with the person's access token (ADR-0018). 502 when the API fails or there is
// no session.
import { ownCommentDefault } from '~/api/comment-default'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const comments = await ownCommentDefault(ownApiClient(event))
  if (!comments) throw createError({ statusCode: 502, message: 'The comment default is unavailable' })
  return { comments }
})
