// Saving «Кто может комментировать по умолчанию» of the own blog (E09-14, ADR-0166): the browser sends the choice here,
// the server sends it on to PUT /profiles/me/comments with the person's access token (ADR-0018).
import { knownCommentPolicy, saveOwnCommentDefault } from '~/api/comment-default'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ comments?: unknown }>(event)) ?? {}
  const chosen = knownCommentPolicy(body.comments)
  if (!chosen) throw createError({ statusCode: 400, message: 'The comment default is missing' })
  const saved = await saveOwnCommentDefault(ownApiClient(event), chosen)
  if (!saved) throw createError({ statusCode: 502, message: 'The comment default was not saved' })
  return { comments: saved }
})
