// A fresh one-time code to publish in the channel (E19-20, ADR-0238): POST /api/v1/profiles/me/channels/request.
export default defineEventHandler((event) => answerTelegramChannels(event, (api) => api.request()))
