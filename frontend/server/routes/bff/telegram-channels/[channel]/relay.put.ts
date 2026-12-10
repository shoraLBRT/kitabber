// What becomes of a channel's new posts (E19-09, E19-16, FR-TG-4, ADR-0242): PUT …/channels/{channel}/relay with
// `{ relay }` — `confirm`, `auto` or `off`.
const modes = new Set(['confirm', 'auto', 'off'])

export default defineEventHandler(async (event) => {
  const body = await readBody<{ relay?: unknown } | null>(event)
  const relay = body?.relay
  if (typeof relay !== 'string' || !modes.has(relay))
    throw createError({ statusCode: 400, message: 'relay is confirm, auto or off' })
  return answerTelegramChannels(event, (api, channel) =>
    api.relay(channel, relay as 'confirm' | 'auto' | 'off'),
  )
})
