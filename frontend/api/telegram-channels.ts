// The Telegram channels of the own blog (E19-20, FR-TG-1, FR-TG-2, ADR-0238, ADR-0241): the list and the open link
// request, a one-time code, the author's confirmation of the channel the code was seen in, the unlinking, and the import
// of a channel's history with its progress and report, and whether the channel's posts show the link to their original
// (E19-12, FR-TG-5, ADR-0244), and the rest of the channel's settings (E19-16, FR-TG-7, ADR-0249): the relay mode, the
// topic the new posts go to, which posts are carried and the guest comments, and the announcements of the platform's
// posts in the channel (E19-19, FR-TG-8, ADR-0257). The calls need the person's access token, which only the site's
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
export type ChannelFilter = components['schemas']['ChannelFilterView']
export type ChannelRelayMode = 'confirm' | 'auto' | 'off'
/** The kinds of posts a filter lets through, in the order the settings show them (ADR-0249). */
export const channelKinds = ['text', 'photo', 'video', 'poll', 'file'] as const
export type ChannelKind = (typeof channelKinds)[number]
/** The longest hashtag and the largest shortest length a filter takes (BlogChannelRules). */
export const filterHashtagMaxLength = 64
export const filterMinLengthMax = 4096
/** What a new import carries (#660, ADR-0247); a stopped import goes on with the choices it was started with. */
export type ChannelImportChoices = components['schemas']['TelegramImportRequest']
/** The largest Telegram Desktop export the API takes (E19-08, ADR-0253): 1 GiB. */
export const channelArchiveMaxBytes = 1024 ** 3

/** The form of an export upload: the archive and the choices, as the API reads them. */
export function channelArchiveForm(
  archive: Blob,
  choices?: ChannelImportChoices,
  name = 'export.zip',
): FormData {
  const form = new FormData()
  form.append('archive', archive, archive instanceof File ? archive.name : name)
  if (choices?.since) form.append('since', choices.since)
  if (typeof choices?.copyMedia === 'boolean') form.append('copyMedia', String(choices.copyMedia))
  if (typeof choices?.includeReposts === 'boolean')
    form.append('includeReposts', String(choices.includeReposts))
  if (typeof choices?.importComments === 'boolean')
    form.append('importComments', String(choices.importComments))
  return form
}

/** What becomes of the posts carried over from a channel that is unlinked (FR-TG-1, E19-18, ADR-0256). */
export type UnlinkedPosts = 'keep' | 'hide'

/** The choice as the site's server takes it from the browser: anything else keeps the posts. */
export const unlinkedPostsOf = (value: unknown): UnlinkedPosts => (value === 'hide' ? 'hide' : 'keep')

export interface TelegramChannelsApi {
  load(): Promise<ChannelsOutcome>
  request(): Promise<ChannelsOutcome>
  cancel(): Promise<ChannelsOutcome>
  confirm(): Promise<ChannelsOutcome>
  /** Unlinks the channel; `posts` is what becomes of the carried-over posts (E19-18): kept, or hidden to drafts. */
  unlink(channel: string, posts?: UnlinkedPosts): Promise<ChannelsOutcome>
  loadImport(channel: string): Promise<ChannelsOutcome>
  startImport(channel: string, choices?: ChannelImportChoices): Promise<ChannelsOutcome>
  /** Starts the import from a Telegram Desktop export the author chose (E19-08, ADR-0253). */
  startArchiveImport(channel: string, archive: Blob, choices?: ChannelImportChoices): Promise<ChannelsOutcome>
  originalLink(channel: string, shown: boolean): Promise<ChannelsOutcome>
  relay(channel: string, relay: ChannelRelayMode): Promise<ChannelsOutcome>
  guestComments(channel: string, taken: boolean): Promise<ChannelsOutcome>
  announcements(channel: string, announced: boolean): Promise<ChannelsOutcome>
  topic(channel: string, topicId: string | null): Promise<ChannelsOutcome>
  filter(channel: string, filter: ChannelFilter): Promise<ChannelsOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff/telegram-channels*). */
export function ownTelegramChannels(client: ApiClient): TelegramChannelsApi {
  const at = (channel: string) => ({ params: { path: { channel } } })
  return {
    load: () => outcome(() => client.GET('/api/v1/profiles/me/channels')),
    request: () => outcome(() => client.POST('/api/v1/profiles/me/channels/request')),
    cancel: () => outcome(() => client.DELETE('/api/v1/profiles/me/channels/request')),
    confirm: () => outcome(() => client.POST('/api/v1/profiles/me/channels/confirm')),
    unlink: (channel, posts = 'keep') =>
      outcome(() =>
        client.DELETE('/api/v1/profiles/me/channels/{channel}', {
          params: { path: { channel }, query: { posts } },
        }),
      ),
    loadImport: (channel) =>
      outcome(() => client.GET('/api/v1/profiles/me/channels/{channel}/import', at(channel))),
    startImport: (channel, choices) =>
      outcome(() =>
        client.POST('/api/v1/profiles/me/channels/{channel}/import', { ...at(channel), body: choices ?? {} }),
      ),
    startArchiveImport: (channel, archive, choices) =>
      outcome(() =>
        client.POST('/api/v1/profiles/me/channels/{channel}/import/archive', {
          ...at(channel),
          body: channelArchiveForm(archive, choices) as never,
          bodySerializer: (body: unknown) => body as FormData,
        }),
      ),
    originalLink: (channel, shown) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/original-link', {
          ...at(channel),
          body: { shown },
        }),
      ),
    relay: (channel, relay) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/relay', { ...at(channel), body: { relay } }),
      ),
    guestComments: (channel, taken) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/guest-comments', {
          ...at(channel),
          body: { taken },
        }),
      ),
    announcements: (channel, announced) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/announcements', {
          ...at(channel),
          body: { announced },
        }),
      ),
    topic: (channel, topicId) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/topic', { ...at(channel), body: { topicId } }),
      ),
    filter: (channel, filter) =>
      outcome(() =>
        client.PUT('/api/v1/profiles/me/channels/{channel}/filter', {
          ...at(channel),
          body: { hashtag: filter.hashtag, kinds: [...filter.kinds], minLength: filter.minLength },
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
    unlink: (channel, posts = 'keep') => bff(`${of(channel)}?posts=${posts}`, 'DELETE'),
    loadImport: (channel) => bff(`${of(channel)}/import`, 'GET'),
    startImport: (channel, choices) => bff(`${of(channel)}/import`, 'POST', { ...choices }),
    // The archive goes through the site's server as a stream, as a file to the media library does.
    startArchiveImport: async (channel, archive, choices) => {
      try {
        const response = await $fetch.raw(`${of(channel)}/import/archive`, {
          method: 'POST',
          body: channelArchiveForm(archive, choices),
          ignoreResponseError: true,
        })
        return { status: response.status, body: response._data }
      } catch {
        return { status: 0 }
      }
    },
    originalLink: (channel, shown) => bff(`${of(channel)}/original-link`, 'PUT', { shown }),
    relay: (channel, relay) => bff(`${of(channel)}/relay`, 'PUT', { relay }),
    guestComments: (channel, taken) => bff(`${of(channel)}/guest-comments`, 'PUT', { taken }),
    announcements: (channel, announced) => bff(`${of(channel)}/announcements`, 'PUT', { announced }),
    topic: (channel, topicId) => bff(`${of(channel)}/topic`, 'PUT', { topicId }),
    filter: (channel, filter) => bff(`${of(channel)}/filter`, 'PUT', { ...filter }),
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
