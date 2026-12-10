// The guest comments from a channel's discussion group (E19-11, E19-16, FR-TG-6, ADR-0245):
// PUT …/channels/{channel}/guest-comments with `{ taken }`.
export default defineEventHandler(async (event) => {
  const body = await readBody<{ taken?: unknown } | null>(event)
  const taken = body?.taken
  if (typeof taken !== 'boolean') throw createError({ statusCode: 400, message: 'taken is true or false' })
  return answerTelegramChannels(event, (api, channel) => api.guestComments(channel, taken))
})
