// Starting or going on with the import of a channel (E19-20, ADR-0241): POST …/channels/{channel}/import.
export default defineEventHandler((event) =>
  answerTelegramChannels(event, (api, channel) => api.startImport(channel)),
)
