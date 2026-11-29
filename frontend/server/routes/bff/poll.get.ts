// A poll of a post for the browser (E05-16, ADR-0146): the reader's vote and, once they voted, the counts. A signed-in
// person's request goes with their access token (it never leaves the server, ADR-0018), a guest's without one: a guest
// sees the options only. Never cached.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadPoll, type PollLookup } from '~/api/polls'

export default defineEventHandler(async (event): Promise<PollLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { id } = getQuery(event)
  if (typeof id !== 'string' || id === '')
    throw createError({ statusCode: 400, message: 'The poll is missing its id' })
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  return loadPoll(client, id)
})
