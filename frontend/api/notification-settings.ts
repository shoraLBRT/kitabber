// The matrix «событие × канал» of the notifications (E12-05, FR-NOTIFY, ADR-0212, docs/ui/settings.md): which events
// reach the person on the site, by push and by mail. The API calls with the person's token are made by the site's
// server (server/routes/bff/notifications/settings, ADR-0018); the browser asks the server. The API names the channels
// that deliver now, so a column comes with its channel.
import type { ApiClient, components } from './client'
import { outcome } from './registration'

export type NotificationSettings = components['schemas']['NotificationSettingsView']

export const notificationChannels = ['site', 'push', 'mail'] as const
export type NotificationChannel = (typeof notificationChannels)[number]

/** The rows the screen has words for; a row a newer API adds is left out until it has them. */
export const notificationEvents = [
  'comment_replies',
  'post_comments',
  'post_replies',
  'mentions',
  'co_authors',
  'subscription_posts',
  'reactions',
  'reposts',
  'subscribers',
  'topics',
  'moderation',
  'digest',
  'telegram',
  'achievements',
] as const
export type NotificationEvent = (typeof notificationEvents)[number]

/** One checkbox of the matrix. */
export interface NotificationChoice {
  event: string | null
  channel: string | null
  enabled: boolean | null
}

/** The API calls with the person's token: the site's server makes them. */
export function ownNotificationSettings(client: ApiClient) {
  return {
    load: () => outcome(() => client.GET('/api/v1/notifications/me/settings')),
    save: (choice: NotificationChoice) =>
      outcome(() => client.PUT('/api/v1/notifications/me/settings', { body: choice })),
  }
}

/** What the browser uses: null when the settings could not be read, false when a choice was not saved. */
export interface NotificationSettingsApi {
  load(): Promise<NotificationSettings | null>
  save(event: NotificationEvent, channel: NotificationChannel, enabled: boolean): Promise<boolean>
}

/** The browser's calls, through the site's own server. */
export function notificationSettingsApi(): NotificationSettingsApi {
  return {
    load: () => $fetch<NotificationSettings>('/bff/notifications/settings').catch(() => null),
    save: (event, channel, enabled) =>
      $fetch('/bff/notifications/settings', { method: 'PUT', body: { event, channel, enabled } }).then(
        () => true,
        () => false,
      ),
  }
}
