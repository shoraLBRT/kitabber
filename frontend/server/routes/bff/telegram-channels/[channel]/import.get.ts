// The latest import of a channel, its progress and report (E19-20, ADR-0241): GET …/channels/{channel}/import.
export default defineEventHandler((event) =>
  answerTelegramChannels(event, (api, channel) => api.loadImport(channel)),
)
