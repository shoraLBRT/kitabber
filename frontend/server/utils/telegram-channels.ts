// The Telegram channels of the own blog through the site's server (E19-20, ADR-0018, ADR-0238, ADR-0241): each route
// of /bff/telegram-channels makes one call with the person's access token and answers with the API's status and
// problem (409 channel_taken, 404 for a channel not linked to the blog). No session: 401; the API unreachable: 502.
import type { H3Event } from 'h3'
import { ownTelegramChannels, type ChannelsOutcome, type TelegramChannelsApi } from '~/api/telegram-channels'

export async function answerTelegramChannels(
  event: H3Event,
  call: (api: TelegramChannelsApi, channel: string) => Promise<ChannelsOutcome>,
): Promise<unknown> {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const result = await call(ownTelegramChannels(ownApiClient(event)), getRouterParam(event, 'channel') ?? '')
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
}
