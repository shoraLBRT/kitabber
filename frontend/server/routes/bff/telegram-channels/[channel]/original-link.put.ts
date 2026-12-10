// Showing or hiding the link to the original on a channel's posts (E19-12, FR-TG-5, ADR-0244):
// PUT …/channels/{channel}/original-link with `{ shown }`.
export default defineEventHandler(async (event) => {
  const body = await readBody<{ shown?: unknown } | null>(event)
  const shown = body?.shown
  if (typeof shown !== 'boolean') throw createError({ statusCode: 400, message: 'shown is true or false' })
  return answerTelegramChannels(event, (api, channel) => api.originalLink(channel, shown))
})
