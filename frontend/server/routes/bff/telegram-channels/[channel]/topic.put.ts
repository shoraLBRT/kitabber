// The topic a channel's new posts go to, or the blog itself with null (E19-16, FR-TG-7, ADR-0249):
// PUT …/channels/{channel}/topic with `{ topicId }`.
export default defineEventHandler(async (event) => {
  const body = await readBody<{ topicId?: unknown } | null>(event)
  const topicId = body?.topicId ?? null
  if (topicId !== null && typeof topicId !== 'string')
    throw createError({ statusCode: 400, message: 'topicId is a topic id or null' })
  return answerTelegramChannels(event, (api, channel) => api.topic(channel, topicId))
})
