// The announcements of the platform's posts in a channel (E19-19, FR-TG-8, ADR-0257):
// PUT …/channels/{channel}/announcements with `{ announced }`.
export default defineEventHandler(async (event) => {
  const body = await readBody<{ announced?: unknown } | null>(event)
  const announced = body?.announced
  if (typeof announced !== 'boolean')
    throw createError({ statusCode: 400, message: 'announced is true or false' })
  return answerTelegramChannels(event, (api, channel) => api.announcements(channel, announced))
})
