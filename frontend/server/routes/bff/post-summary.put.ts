// The author turns the automatic summary of their post off or on (E17-11, ADR-0271): the browser sends the choice here,
// the server sends it on to PUT /api/v1/posts/{id}/summary with the person's access token (ADR-0018).
import { switchPostSummary } from '~/api/post-summary'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ id?: unknown; enabled?: unknown }>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id)) throw createError({ statusCode: 400, message: 'The post is missing' })
  if (typeof body.enabled !== 'boolean')
    throw createError({ statusCode: 400, message: 'The summary switch is missing' })
  const summary = await switchPostSummary(ownApiClient(event), id, body.enabled)
  if (!summary) throw createError({ statusCode: 502, message: 'The summary switch was not saved' })
  return summary
})
