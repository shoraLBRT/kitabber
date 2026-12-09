// Dropping the open link request (E19-20, ADR-0238): DELETE /api/v1/profiles/me/channels/request.
export default defineEventHandler((event) => answerTelegramChannels(event, (api) => api.cancel()))
