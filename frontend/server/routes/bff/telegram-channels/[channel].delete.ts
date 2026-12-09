// Unlinking a channel of the own blog (E19-20, ADR-0238): DELETE /api/v1/profiles/me/channels/{channel}.
export default defineEventHandler((event) =>
  answerTelegramChannels(event, (api, channel) => api.unlink(channel)),
)
