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

/** The message of a send (E13-03, E13-04): the API checks the text and the pictures, a wrong picture id is refused here. */
export async function messageInputOf(
  event: H3Event,
): Promise<{ text: string; clientId: string | null; images: string[] }> {
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const images = Array.isArray(body.images) ? body.images.map(String) : []
  if (images.some((image) => !uuid.test(image)))
    throw createError({ statusCode: 400, message: 'Not a picture' })
  return {
    text: typeof body.text === 'string' ? body.text : '',
    clientId: typeof body.clientId === 'string' && uuid.test(body.clientId) ? body.clientId : null,
    images,
  }
}
