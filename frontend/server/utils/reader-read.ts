// A public read as this reader (ADR-0223): each route under server/routes/bff/reader answers one GET of the API at the
// same path, with the person's access token (it never leaves the server, ADR-0018) and their address (ADR-0016). When
// the session ended while the page was open the API is asked as by a guest, so the feed goes on instead of failing.
// The status and the body are the API's; the answer is one person's, so it is never cached.
import type { H3Event } from 'h3'
import { createApiClient, type ApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu

/** The API's answer, its body taken as text (`parseAs: 'text'`): a tree of 1000 comments is passed on unparsed. */
type ReaderAnswer = { data?: string; error?: unknown; response: Response }

export async function readerRead(
  event: H3Event,
  read: (client: ApiClient) => Promise<ReaderAnswer>,
): Promise<unknown> {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  let answer: ReaderAnswer
  try {
    answer = await read(client)
  } catch {
    throw createError({ statusCode: 502, message: 'The API is unreachable' })
  }
  setResponseStatus(event, answer.response.status)
  setResponseHeader(event, 'content-type', 'application/json')
  return answer.data ?? answer.error ?? null
}

/** The id in the route's path: a UUID, or the request is refused before it reaches the API. */
export function readerIdOf(event: H3Event): string {
  const id = getRouterParam(event, 'id') ?? ''
  if (!uuid.test(id)) throw createError({ statusCode: 404, message: 'Not found' })
  return id
}

/** The cursor of the page before, passed back as it came. */
export function readerCursorOf(event: H3Event): { cursor?: string } {
  const { cursor } = getQuery(event)
  return typeof cursor === 'string' && cursor !== '' ? { cursor } : {}
}

/** How many levels of the comments to read. */
export function readerLevelsOf(event: H3Event): number {
  const levels = Number(getQuery(event).levels)
  if (!Number.isInteger(levels) || levels < 1)
    throw createError({ statusCode: 400, message: 'Not a number of levels' })
  return levels
}
