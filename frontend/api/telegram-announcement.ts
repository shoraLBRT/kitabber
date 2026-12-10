// The announcement of the author's post in their Telegram channels (E19-19, FR-TG-8, ADR-0257): which channels have
// announcements on and where the post was announced, and the one action that announces it in every one of them. The
// calls need the person's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/telegram-announcement.
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'

export type TelegramAnnouncementOutcome = RegistrationOutcome
export type TelegramAnnouncement = components['schemas']['TelegramAnnouncementView']
export type TelegramAnnouncementChannel = components['schemas']['TelegramAnnouncementChannelView']

export interface TelegramAnnouncementApi {
  /** 200 with the post's announcements. */
  load(postId: string): Promise<TelegramAnnouncementOutcome>
  /** 202 with the announcements on their way; 409 when there is nothing to announce. */
  announce(postId: string): Promise<TelegramAnnouncementOutcome>
}

/** The API calls with the person's token: the site's server makes them. */
export function ownTelegramAnnouncement(client: ApiClient): TelegramAnnouncementApi {
  const at = (id: string) => ({ params: { path: { id } } })
  return {
    load: (id) => outcome(() => client.GET('/api/v1/posts/{id}/telegram-announcement', at(id))),
    announce: (id) => outcome(() => client.POST('/api/v1/posts/{id}/telegram-announcement', at(id))),
  }
}

async function bff(method: 'GET' | 'POST', id: string): Promise<TelegramAnnouncementOutcome> {
  try {
    const response = await $fetch.raw('/bff/telegram-announcement', {
      method,
      query: method === 'GET' ? { id } : undefined,
      body: method === 'POST' ? { id } : undefined,
      ignoreResponseError: true,
    })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function telegramAnnouncementApi(): TelegramAnnouncementApi {
  return {
    load: (id) => bff('GET', id),
    announce: (id) => bff('POST', id),
  }
}

/** Whether a channel may still be announced in: not yet, or it failed. */
export const announceable = (channel: TelegramAnnouncementChannel): boolean =>
  channel.status === 'ready' || channel.status === 'failed'
