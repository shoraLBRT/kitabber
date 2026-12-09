// The latest import of a channel, its progress and report (E19-20, ADR-0241): GET …/channels/{channel}/import. A channel
// never imported (the API's 404) answers 200 with null here, so the wizard's first look logs no failed request.
export default defineEventHandler((event) =>
  answerTelegramChannels(event, async (api, channel) => {
    const result = await api.loadImport(channel)
    return result.status === 404 ? { status: 200, body: null } : result
  }),
)
