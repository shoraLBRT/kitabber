// Bringing a version of the author's post back (E07-09, ADR-0156): POST /api/v1/posts/{id}/versions/{number}/restore
// with the person's access token (ADR-0018) and the revision the author saw. The answer is the post as it now is; a
// refusal keeps the API's status and body (409 when the post moved on, 400 when the version fails the checks).
import { ownPostVersions } from '~/api/post-versions'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  const { number, expectedRevision } = body
  if (!/^[0-9a-fA-F-]{36}$/.test(id) || !Number.isInteger(number) || !Number.isInteger(expectedRevision))
    throw createError({ statusCode: 400, message: 'The post, the version or the revision is missing' })
  const result = await ownPostVersions(ownApiClient(event)).restore(
    id,
    number as number,
    expectedRevision as number,
  )
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})
