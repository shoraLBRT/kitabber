// A page of the list of those who reacted (E10-04, ADR-0129) for the browser. The list is open to everyone, but a post
// whose author shows posts to signed-in readers only lists them to signed-in readers, so a signed-in person's request
// goes with their access token (it never leaves the server, ADR-0018); a guest's goes without one. Never cached.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadReactors, type ReactorListLookup } from '~/api/reactions'

export default defineEventHandler(async (event): Promise<ReactorListLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { target, id, cursor } = getQuery(event)
  if (typeof id !== 'string' || id === '' || (target !== 'post' && target !== 'comment'))
    throw createError({ statusCode: 400, message: 'The list is missing its target' })
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  return loadReactors(client, target, id, typeof cursor === 'string' && cursor !== '' ? cursor : null)
})
