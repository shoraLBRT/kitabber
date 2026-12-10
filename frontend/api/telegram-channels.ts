// The Telegram channels of the own blog (E19-20, FR-TG-1, FR-TG-2, ADR-0238, ADR-0241): the list and the open link
// request, a one-time code, the author's confirmation of the channel the code was seen in, the unlinking, and the import
// of a channel's history with its progress and report, and whether the channel's posts show the link to their original
// (E19-12, FR-TG-5, ADR-0244). The calls need the person's access token, which only the site's
// server holds (ADR-0018), so the browser goes through /bff/telegram-channels (server/routes/bff/telegram-channels*).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'

/** The API's status and body as the site's server passed them on; status 0 when the call did not reach it. */
export type ChannelsOutcome = RegistrationOutcome

export type OwnChannels = components['schemas']['OwnChannelsView']
export type LinkedChannel = components['schemas']['LinkedChannelView']
export type ChannelLinkRequest = components['schemas']['ChannelLinkRequestView']
export type ChannelImport = components['schemas']['TelegramImportView']
export type ChannelImportProblem = components['schemas']['TelegramImportProblemView']
/** What a new import carries (#660, ADR-0247); a stopped import goes on with the choices it was started with. */
export type ChannelImportChoices = components['schemas']['TelegramImportRequest']

export interface TelegramChannelsApi {
  load(): Promise<ChannelsOutcome>
  request(): Promise<ChannelsOutcome>
  cancel(): Promise<ChannelsOutcome>
  confirm(): Promise<ChannelsOutcome>
  unlink(channel: string): Promise<ChannelsOutcome>
  loadImport(channel: string): Promise<ChannelsOutcome>
  startImport(channel: string, choices?: ChannelImportChoices): Promise<ChannelsOutcome>
  originalLink(channel: string, shown: boolean): Promise<ChannelsOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff/telegram-channels*). */
export function ownTelegramChannels(client: ApiClient): TelegramChannelsApi {
  const at = (channel: string) => ({ params: { path: { channel } } })
  return {
    load: () => outcome(() => client.GET('/api/v1/profiles/me/channels')),
    request: () => outcome(() => client.POST('/api/v1/profiles/me/channels/request')),
    cancel: () => outcome(() => client.DELETE('/api/v1/profiles/me/channels/request')),
    confirm: () => outcome(() => client.POST('/api/v1/profiles/me/channels/confirm')),
    unlink: (channel) => outcome(() => client.DELETE('/api/v1/profiles/me/channels/{channel}', at(channel))),
    loadImport: (channel) =>
      outcome(() => client.GET('/api/v1/profiles/me/channels/{channel}/import', at(channel))),
    startImport: (channel, choices) =>
      outcome(() =>
        client.POST('/api/v1/profiles/me/channels/{channel}/import', { ...at(channel), body: choices ?? {} }),
      ),
    originalLink: (channel, shown) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/original-link', {
          ...at(channel),
          body: { shown },
        }),
      ),
  }
}

async function bff(
  path: string,
  method: 'GET' | 'POST' | 'PUT' | 'DELETE',
  body?: Record<string, unknown>,
): Promise<ChannelsOutcome> {
  try {
    const response = await $fetch.raw(path, { method, body, ignoreResponseError: true })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function telegramChannelsApi(): TelegramChannelsApi {
  const base = '/bff/telegram-channels'
  const of = (channel: string) => `${base}/${encodeURIComponent(channel)}`
  return {
    load: () => bff(base, 'GET'),
    request: () => bff(`${base}/request`, 'POST'),
    cancel: () => bff(`${base}/request`, 'DELETE'),
    confirm: () => bff(`${base}/confirm`, 'POST'),
    unlink: (channel) => bff(of(channel), 'DELETE'),
    loadImport: (channel) => bff(`${of(channel)}/import`, 'GET'),
    startImport: (channel, choices) => bff(`${of(channel)}/import`, 'POST', { ...choices }),
    originalLink: (channel, shown) => bff(`${of(channel)}/original-link`, 'PUT', { shown }),
  }
}

/** The `code` of an API problem (`channel_taken`, `channel_code_expired`…), if the body is one. */
export function problemCode(body: unknown): string | undefined {
  const code = (body as { code?: unknown } | null | undefined)?.code
  return typeof code === 'string' ? code : undefined
}

/** How a channel is named on the screen: its public address without the scheme, or its number. */
export function channelName(channel: { channel: string; url: string | null; title?: string | null }): string {
  if (channel.title) return channel.title
  if (channel.url) return channel.url.replace(/^https?:\/\//, '')
  return channel.channel
}
