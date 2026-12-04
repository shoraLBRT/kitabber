// An appeal of a sanction or a ban (E15-21, ADR-0192): POST /api/v1/moderation/appeals with the person's access token
// (ADR-0018), answered with the API's status and body or problem. Anything but an appeal is refused here.
import { appealInputOf, ownAppeals } from '~/api/appeals'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const input = appealInputOf(await readBody(event))
  if (!input) throw createError({ statusCode: 400, message: 'The appeal is missing' })
  const result = await ownAppeals(ownApiClient(event)).file(input)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})
