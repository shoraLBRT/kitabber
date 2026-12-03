// A topic moderator's action on a post of the topic from the «…» menu of its page (E11-09, ADR-0186): pin, unpin or
// remove from the topic. The server makes the call with the person's access token (it never leaves the server,
// ADR-0018); a refusal keeps the API's status, and 204 says it is done.
import { moderateTopicPost, topicModerationActionOf } from '~/api/topic-moderation'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const input = topicModerationActionOf(await readBody(event))
  if (!input) throw createError({ statusCode: 400, message: 'The action is missing' })
  const status = await moderateTopicPost(ownApiClient(event), input)
  if (status === 0 || status >= 300)
    throw createError({ statusCode: status || 502, message: 'The post was not changed' })
  setResponseStatus(event, 204)
  return null
})
