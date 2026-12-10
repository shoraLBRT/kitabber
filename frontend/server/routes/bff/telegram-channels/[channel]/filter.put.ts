// Which new posts of a channel are carried over (E19-16, FR-TG-7, ADR-0249): PUT …/channels/{channel}/filter with
// `{ hashtag, kinds, minLength }`; the API checks the values and answers 400 with the field.
export default defineEventHandler(async (event) => {
  const body = await readBody<{ hashtag?: unknown; kinds?: unknown; minLength?: unknown } | null>(event)
  const hashtag = typeof body?.hashtag === 'string' ? body.hashtag : null
  const kinds = Array.isArray(body?.kinds) ? body.kinds.filter((k): k is string => typeof k === 'string') : []
  const minLength = typeof body?.minLength === 'number' ? body.minLength : 0
  return answerTelegramChannels(event, (api, channel) => api.filter(channel, { hashtag, kinds, minLength }))
})
