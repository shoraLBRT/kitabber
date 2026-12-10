// A fake of the channel calls for the component tests (E19-20): an in-memory blog with its channels, the open link
// request and the imports, answering as the API does (ADR-0238, ADR-0241). `seeCode` plays the bot seeing the code in a
// channel; `advance` moves an import on as the background workers would.
import { vi } from 'vitest'
import type {
  ChannelFilter,
  ChannelImport,
  ChannelRelayMode,
  ChannelImportChoices,
  ChannelLinkRequest,
  ChannelsOutcome,
  LinkedChannel,
  TelegramChannelsApi,
} from '../../api/telegram-channels'

export const now = Date.parse('2026-12-10T10:00:00Z')

export function fakeChannels(
  options: { channels?: LinkedChannel[]; request?: ChannelLinkRequest | null } = {},
) {
  const state = {
    channels: [...(options.channels ?? [])],
    request: options.request ?? null,
    imports: new Map<string, ChannelImport>(),
    taken: new Set<string>(),
    /** The status every call answers with instead, as a broken connection would (0) or a lost session (401). */
    fail: null as number | null,
  }
  const answer = (status: number, body?: unknown): Promise<ChannelsOutcome> =>
    Promise.resolve(state.fail !== null ? { status: state.fail } : { status, body })

  const api = {
    load: vi.fn(() => answer(200, { channels: state.channels, request: state.request })),
    request: vi.fn(() => {
      state.request = {
        code: 'ABCD-EFGH-JKLM',
        expiresAt: new Date(now + 86_400_000).toISOString(),
        seen: null,
      }
      return answer(200, state.request)
    }),
    cancel: vi.fn(() => {
      state.request = null
      return answer(204)
    }),
    confirm: vi.fn(() => {
      const seen = state.request?.seen
      if (!seen) return answer(409, { status: 409, code: 'channel_code_not_seen' })
      if (state.taken.has(seen.channel)) return answer(409, { status: 409, code: 'channel_taken' })
      const linked = {
        channel: seen.channel,
        url: seen.url,
        linkedAt: new Date(now).toISOString(),
        relay: 'confirm',
        originalLink: true,
        guestComments: false,
        announcements: false,
        topicId: null,
        filter: { hashtag: null, kinds: ['text', 'photo', 'video', 'poll', 'file'], minLength: 0 },
      }
      state.channels.push(linked)
      state.request = null
      return answer(200, linked)
    }),
    unlink: vi.fn((channel: string) => {
      state.channels = state.channels.filter((c) => c.channel !== channel)
      return answer(204)
    }),
    loadImport: vi.fn((channel: string) => {
      const found = state.imports.get(channel)
      return found ? answer(200, structuredClone(found)) : answer(404, { status: 404, code: 'not_found' })
    }),
    originalLink: vi.fn((channel: string, shown: boolean) => {
      const found = state.channels.find((c) => c.channel === channel)
      if (!found) return answer(404, { status: 404, code: 'not_found' })
      found.originalLink = shown
      return answer(200, { ...found })
    }),
    relay: vi.fn((channel: string, relay: ChannelRelayMode) => change(channel, { relay })),
    guestComments: vi.fn((channel: string, taken: boolean) => change(channel, { guestComments: taken })),
    announcements: vi.fn((channel: string, announced: boolean) =>
      change(channel, { announcements: announced }),
    ),
    topic: vi.fn((channel: string, topicId: string | null) =>
      topicId === 'hidden-topic'
        ? answer(400, { status: 400, errors: { topicId: ['Такой темы нет или в неё больше не пишут.'] } })
        : change(channel, { topicId }),
    ),
    filter: vi.fn((channel: string, filter: ChannelFilter) =>
      change(channel, { filter: { ...filter, hashtag: filter.hashtag?.toLowerCase() ?? null } }),
    ),
    startImport: vi.fn((channel: string, choices?: ChannelImportChoices) => {
      if (!state.channels.some((c) => c.channel === channel))
        return answer(404, { status: 404, code: 'channel_not_linked' })
      const running = importOf(channel, {
        status: 'running',
        progress: 0,
        since: choices?.since ?? null,
        copyMedia: choices?.copyMedia ?? true,
        includeReposts: choices?.includeReposts ?? false,
        importComments: choices?.importComments ?? true,
      })
      state.imports.set(channel, running)
      return answer(202, structuredClone(running))
    }),
    // The fake API's checks of an export (E19-08): a file named «other.zip» is another channel's, «notes.zip» no export.
    startArchiveImport: vi.fn((channel: string, archive: Blob, choices?: ChannelImportChoices) => {
      if (!state.channels.some((c) => c.channel === channel))
        return answer(404, { status: 404, code: 'channel_not_linked' })
      const name = archive instanceof File ? archive.name : ''
      if (name === 'other.zip') return answer(422, { status: 422, code: 'archive_wrong_channel' })
      if (name === 'notes.zip') return answer(422, { status: 422, code: 'archive_invalid' })
      const running = importOf(channel, {
        status: 'running',
        source: 'archive',
        since: choices?.since ?? null,
        copyMedia: choices?.copyMedia ?? true,
        includeReposts: choices?.includeReposts ?? false,
        importComments: choices?.importComments ?? true,
      })
      state.imports.set(channel, running)
      return answer(202, structuredClone(running))
    }),
  } satisfies TelegramChannelsApi

  function change(channel: string, setting: Partial<LinkedChannel>): Promise<ChannelsOutcome> {
    const found = state.channels.find((c) => c.channel === channel)
    if (!found) return answer(404, { status: 404, code: 'not_found' })
    // A failed call changes nothing, as the API it did not reach.
    if (state.fail === null) Object.assign(found, setting)
    return answer(200, { ...found })
  }

  function seeCode(
    channel = '-1001',
    title: string | null = 'Записки',
    url: string | null = 'https://t.me/zapiski',
  ) {
    if (state.request)
      state.request = { ...state.request, seen: { channel, title, url, seenAt: new Date(now).toISOString() } }
  }

  function advance(channel: string, change: Partial<ChannelImport>) {
    state.imports.set(channel, { ...state.imports.get(channel)!, ...change })
  }

  return { api, state, seeCode, advance }
}

export function importOf(channel: string, change: Partial<ChannelImport> = {}): ChannelImport {
  return {
    id: '0195f3a0-0000-7000-8000-00000000aaaa',
    channel,
    status: 'running',
    source: 'gateway',
    stopReason: null,
    since: null,
    copyMedia: true,
    includeReposts: false,
    importComments: true,
    commentsFailure: null,
    progress: 0,
    imported: 0,
    skipped: 0,
    failed: 0,
    startedAt: new Date(now).toISOString(),
    finishedAt: null,
    problems: [],
    ...change,
  }
}

export const linked = (channel = '-1001', url: string | null = 'https://t.me/zapiski'): LinkedChannel => ({
  channel,
  url,
  linkedAt: new Date(now).toISOString(),
  relay: 'confirm',
  originalLink: true,
  guestComments: false,
  announcements: false,
  topicId: null,
  filter: { hashtag: null, kinds: ['text', 'photo', 'video', 'poll', 'file'], minLength: 0 },
})
