// The author turns the reading of their post aloud off or on (E17-12, ADR-0272): the browser sends the choice here,
// the server sends it on to PUT /api/v1/posts/{id}/audio with the person's access token (ADR-0018).
import { switchPostAudio } from '~/api/post-audio'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ id?: unknown; enabled?: unknown }>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id)) throw createError({ statusCode: 400, message: 'The post is missing' })
  if (typeof body.enabled !== 'boolean')
    throw createError({ statusCode: 400, message: 'The reading switch is missing' })
  const audio = await switchPostAudio(ownApiClient(event), id, body.enabled)
  if (!audio) throw createError({ statusCode: 502, message: 'The reading switch was not saved' })
  return audio
})
