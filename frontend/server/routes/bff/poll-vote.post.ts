// A vote in a poll from the browser (E05-16, ADR-0146): the browser sends the poll and the options picked, the server
// sends PUT …/vote (or DELETE …/vote for no options) with the person's access token (it never leaves the server,
// ADR-0018). The answer is the outcome (the poll after it, the server's reason, signed out), not the API's.
import { votePoll, type PollVoteResult } from '~/api/polls'

export default defineEventHandler(async (event): Promise<PollVoteResult> => {
  setResponseHeader(event, 'cache-control', 'no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  const options = Array.isArray(body.options) ? body.options : null
  if (id === '' || !options || options.some((o) => typeof o !== 'string'))
    throw createError({ statusCode: 400, message: 'The vote is missing its poll or options' })
  return votePoll(ownApiClient(event), id, options as string[])
})
