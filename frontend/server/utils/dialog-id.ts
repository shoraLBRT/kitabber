// The dialog of a /bff/dialogs/{id}… request (E13-03): a UUID, or the request is refused before it reaches the API.
import type { H3Event } from 'h3'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu

export function dialogIdOf(event: H3Event): string {
  const id = getRouterParam(event, 'id') ?? ''
  if (!uuid.test(id)) throw createError({ statusCode: 404, message: 'No such dialog' })
  return id
}

/** The message of a /bff/dialogs/{id}/messages/{message} request (E13-05), under the same rule. */
export function messageIdOf(event: H3Event): string {
  const id = getRouterParam(event, 'message') ?? ''
  if (!uuid.test(id)) throw createError({ statusCode: 404, message: 'No such message' })
  return id
}
