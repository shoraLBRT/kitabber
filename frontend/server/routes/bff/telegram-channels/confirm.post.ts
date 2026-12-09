// Linking the channel the code was seen in (E19-20, ADR-0238): POST /api/v1/profiles/me/channels/confirm.
export default defineEventHandler((event) => answerTelegramChannels(event, (api) => api.confirm()))
