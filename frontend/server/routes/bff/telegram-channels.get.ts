// The channels of the own blog and the open link request (E19-20): GET /api/v1/profiles/me/channels.
export default defineEventHandler((event) => answerTelegramChannels(event, (api) => api.load()))
