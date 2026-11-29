// The history of versions of the author's post (E07-09, ADR-0156): GET /api/v1/posts/{id}/versions, or one version
// with `number`, with the person's access token (it never leaves the server, ADR-0018), answered with the API's status
// and body. No session: 401. Never cached.
import { ownPostVersions } from '~/api/post-versions'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { id, number } = getQuery(event)
  if (typeof id !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(id))
    throw createError({ statusCode: 400, message: 'The post is missing' })
  if (number !== undefined && !/^\d{1,9}$/.test(String(number)))
    throw createError({ statusCode: 400, message: 'The version is not a number' })
  const versions = ownPostVersions(ownApiClient(event))
  const result = number === undefined ? await versions.list(id) : await versions.get(id, Number(number))
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})
