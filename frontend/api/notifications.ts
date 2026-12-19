// The notifications of the signed-in person (E12-02, FR-NOTIFY, ADR-0093, docs/ui/notifications.md): the feed newest
// first, page by page with a cursor, the number of the unread ones for the header's counter, and marking the shown ones
// read. The calls need the person's access token, which only the site's server holds (ADR-0018), so the browser goes
// through /bff/notifications (server/routes/bff/notifications*.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import { commentHash } from './comments'
import { draftEditorPath } from './drafts'
import { blogPath } from './profiles'
import { termText } from './restrictions'
import type { components } from './schema'
import { t } from '../i18n'

export type NotificationsOutcome = RegistrationOutcome

/** One notification of the feed. */
export type Notification = components['schemas']['NotificationView']

/** A page of the feed. */
export type NotificationPage = components['schemas']['CursorPageOfNotificationView']

export interface NotificationsApi {
  load(cursor?: string | null): Promise<NotificationsOutcome>
  unread(): Promise<NotificationsOutcome>
  markRead(ids: readonly string[]): Promise<NotificationsOutcome>
  /** «Прочитать все» (E12-03, ADR-0122): every notification of the person, shown or not. */
  markAllRead(): Promise<NotificationsOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff). */
export function ownNotifications(client: ApiClient) {
  return {
    load: (cursor?: string | null) =>
      outcome(() => client.GET('/api/v1/notifications/me', { params: { query: cursor ? { cursor } : {} } })),
    unread: () => outcome(() => client.GET('/api/v1/notifications/me/unread')),
    markRead: (ids: readonly string[]) =>
      outcome(() => client.POST('/api/v1/notifications/me/read', { body: { ids: [...ids] } })),
    markAllRead: () => outcome(() => client.POST('/api/v1/notifications/me/read-all')),
  }
}

async function bff(
  path: string,
  method: 'GET' | 'POST',
  options: { query?: Record<string, string>; body?: Record<string, unknown> } = {},
): Promise<NotificationsOutcome> {
  try {
    const response = await $fetch.raw(path, { method, ignoreResponseError: true, ...options })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function notificationsApi(): NotificationsApi {
  return {
    load: (cursor) => bff('/bff/notifications', 'GET', { query: cursor ? { cursor } : {} }),
    unread: () => bff('/bff/notifications/unread', 'GET'),
    markRead: (ids) => bff('/bff/notifications/read', 'POST', { body: { ids: [...ids] } }),
    markAllRead: () => bff('/bff/notifications/read-all', 'POST'),
  }
}

/** The unread number of an answer of `unread` or `markRead`; `null` when the call failed. */
export function unreadOf(result: NotificationsOutcome): number | null {
  const unread = (result.body as { unread?: unknown } | undefined)?.unread
  return result.status === 200 && typeof unread === 'number' ? unread : null
}

/** The counter's text: «99+» above 99. */
export function badgeText(count: number): string {
  return count > 99 ? '99+' : String(count)
}

/** The types of a moderator's decision about the reader's post (E15-04, ADR-0169): from «Модерация», not a person. */
const moderationTypes = new Set([
  'moderation_sanction',
  'moderation_sanction_lifted',
  // A ban of the reader's account and its lift (E15-05, ADR-0171).
  'account_restricted',
  'account_restriction_lifted',
  // A comment or an image of the reader's taken off in the review queue (E15-16, ADR-0190).
  'moderation_content_rejected',
  // The final outcome of the reader's appeal (E15-21, ADR-0192).
  'moderation_appeal_upheld',
  'moderation_appeal_overturned',
])

/**
 * The types of an administrator's action on the reader's topic (E15-12, ADR-0176): from «Администрация», not a person.
 */
const administrationTypes = new Set(['topic_merged', 'topic_owner_assigned', 'topic_owner_removed'])

/**
 * A new post of the reader's Telegram channel waits as their draft (E19-10, ADR-0243): from «Telegram», with
 * «Опубликовать», «Править» and «Пропустить»; the row goes when the proposal is answered.
 */
export const telegramProposalType = 'telegram_post_proposal'

/**
 * A post of the reader's Telegram channel was edited there after they had edited it here (E19-11, ADR-0254): from
 * «Telegram»; the row leads to the post, the channel's edit waits for the author to apply or dismiss it.
 */
export const telegramEditType = 'telegram_post_edit'

/**
 * The reader earned an achievement (E16-14c, ADR-0260): the row starts with «Новая ачивка» and leads to their own blog,
 * where the achievements are — the actor of such a row is the reader.
 */
const achievementType = 'achievement_awarded'

const restrictionKinds = ['general', 'messages'] as const

const sanctions = [
  'feed_exclusion',
  'topic_removal',
  'unpublishing',
  'deletion',
  'purge',
  'legal_block',
  'comment_deletion',
  'comment_thread_hiding',
] as const

const rejectedKinds = ['comment', 'image'] as const

/** Whether the row is a moderator's decision (E15-04): it names no person. */
export function isModeration(notification: Partial<Pick<Notification, 'type'>>): boolean {
  return moderationTypes.has(notification.type ?? '')
}

/**
 * The person who acted, as the row names them: the blog's name, else its nickname, else «Пользователь»; a moderator's
 * decision is from «Модерация» (E15-04).
 */
export function actorName(
  notification: Pick<Notification, 'actor'> & Partial<Pick<Notification, 'type'>>,
): string {
  if (isModeration(notification)) return t('notifications.moderation')
  if (administrationTypes.has(notification.type ?? '')) return t('notifications.administration')
  if (notification.type === telegramProposalType || notification.type === telegramEditType)
    return t('notifications.telegram')
  if (notification.type === achievementType) return t('notifications.achievement')
  const { name, nickname } = notification.actor
  return name ?? (nickname ? `@${nickname}` : t('notifications.someone'))
}

/** How many more people a grouped row stands for (E12-03): «и ещё 9» for ten; `null` for a row of one. */
export function othersText(notification: Partial<Pick<Notification, 'actorCount'>>): string | null {
  const others = (notification.actorCount ?? 1) - 1
  return others > 0 ? t('notifications.others', { count: others }) : null
}

/**
 * What happened, after the person's name: «ответил на ваш комментарий», and for a row of several people (E12-03)
 * «оценили вашу публикацию». An unknown type is a plain row.
 */
export function actionText(
  notification: Pick<Notification, 'type'> &
    Partial<Pick<Notification, 'actorCount' | 'moderation' | 'achievement'>>,
): string {
  if (notification.type === 'account_restricted' || notification.type === 'account_restriction_lifted') {
    const kind = restrictionKinds.find((k) => k === notification.moderation?.sanction) ?? 'general'
    return notification.type === 'account_restricted'
      ? t(`notifications.restricted.${kind}`, { term: termText(notification.moderation?.until) })
      : t(`notifications.restrictionLifted.${kind}`)
  }
  if (notification.type === 'moderation_appeal_upheld') return t('notifications.appealUpheld')
  if (notification.type === 'moderation_appeal_overturned') return t('notifications.appealOverturned')
  if (notification.type === 'moderation_content_rejected') {
    const kind = rejectedKinds.find((k) => k === notification.moderation?.sanction)
    return kind ? t(`notifications.rejected.${kind}`) : t('notifications.sanctionChanged')
  }
  if (isModeration(notification)) {
    const sanction = sanctions.find((s) => s === notification.moderation?.sanction)
    const lifted = notification.type === 'moderation_sanction_lifted'
    if (!sanction || (lifted && sanction === 'purge')) return t('notifications.sanctionChanged')
    return lifted
      ? t(`notifications.sanctionLifted.${sanction as Exclude<typeof sanction, 'purge'>}`)
      : t(`notifications.sanction.${sanction}`)
  }
  if ((notification.actorCount ?? 1) > 1) {
    switch (notification.type) {
      case 'post_comment':
        return t('notifications.grouped.postComment')
      case 'reaction':
        return t('notifications.grouped.reaction')
      case 'new_subscriber':
        return t('notifications.grouped.newSubscriber')
      case 'repost':
        return t('notifications.grouped.repost')
    }
  }
  switch (notification.type) {
    case 'comment_reply':
      return t('notifications.commentReply')
    case 'post_comment':
      return t('notifications.postComment')
    case 'reaction':
      return t('notifications.reaction')
    case 'mention':
      return t('notifications.mention')
    case 'new_subscriber':
      return t('notifications.newSubscriber')
    case 'repost':
      return t('notifications.repost')
    case 'subscription_post':
      return t('notifications.subscriptionPost')
    case 'topic_transfer_offer':
      return t('notifications.topicTransferOffer')
    case 'topic_merged':
      return t('notifications.topicMerged')
    case 'topic_owner_assigned':
      return t('notifications.topicOwnerAssigned')
    case 'topic_owner_removed':
      return t('notifications.topicOwnerRemoved')
    case 'post_mention':
      return t('notifications.postMention')
    case telegramProposalType:
      return t('notifications.telegramPostProposal')
    case telegramEditType:
      return t('notifications.telegramPostEdit')
    case achievementType:
      return notification.achievement
        ? t('notifications.achievementAwarded', { title: notification.achievement })
        : t('notifications.achievementAwardedUnnamed')
    case 'co_author_invitation':
      return t('notifications.coAuthorInvitation')
    case 'post_reply':
      return t('notifications.postReply')
    case 'comment_thread_deleted':
      return t('notifications.commentThreadDeleted')
    default:
      return t('notifications.unknownType')
  }
}

/**
 * The reason of a moderator's sanction, the point of the rules it stands on (E15-16, ADR-0190) and the moderator's
 * words (E15-04): «Причина: Спам и обман (пункт 4 правил). Ссылки на казино»; `null` for the other rows and a sanction
 * lifted. «Другое» and a notification written before E15-16 have no point.
 */
export function reasonText(notification: Partial<Pick<Notification, 'moderation' | 'type'>>): string | null {
  const moderation = notification.moderation
  // A decided appeal (E15-21) carries the moderator's answer alone.
  if (notification.type?.startsWith('moderation_appeal_'))
    return moderation?.note ? t('notifications.appealAnswer', { answer: moderation.note }) : null
  if (!moderation?.reason) return null
  const reason = moderation.rule
    ? t('notifications.reasonWithRule', { reason: moderation.reason, rule: moderation.rule })
    : t('notifications.reason', { reason: moderation.reason })
  return moderation.note ? `${reason} ${moderation.note}` : reason
}

/**
 * Whether the row offers «Обжаловать» (E15-21, ADR-0192): a sanction of the reader's post or a ban of the reader. A
 * block on a request of an authority and a post erased for good are not appealed; the page of appeals tells whether the
 * decision still holds and was not appealed yet.
 */
export function isAppealable(notification: Partial<Pick<Notification, 'type' | 'moderation'>>): boolean {
  if (notification.type === 'account_restricted') return true
  return (
    notification.type === 'moderation_sanction' &&
    !['purge', 'legal_block'].includes(notification.moderation?.sanction ?? '')
  )
}

/**
 * Where the row leads: the post (to the comment, when there is one), the management page of a topic offered to the
 * reader (E11-12), or, for a subscriber, their blog, and for an achievement, the reader's own (E16-14c). The id alone finds
 * a post and the site leads on to its canonical address (ADR-0041), so the row needs no blog of the post.
 */
export function notificationLink(notification: Notification): string | null {
  // A post a moderator deleted is not there to open (E15-04).
  if (
    notification.type === 'moderation_sanction' &&
    ['deletion', 'purge'].includes(notification.moderation?.sanction ?? '')
  )
    return null
  // An appeal upheld leads to the page of appeals, where the decision stays with the answer; one overturned to the post
  // or the comment it gave back (the common path below), or nowhere for a ban (E15-21).
  if (notification.type === 'moderation_appeal_upheld') return '/appeals'
  // A proposal of a channel's post leads to the editor with its draft (E19-10, ADR-0243).
  if (notification.type === telegramProposalType && notification.postId)
    return draftEditorPath(notification.postId)
  if (notification.type === 'moderation_appeal_overturned' && !notification.postId) return null
  // A comment a moderator deleted or hid is not shown: the row leads to its post (E15-04b, ADR-0225).
  if (notification.type === 'moderation_sanction' && notification.postId) return `/u/-/${notification.postId}`
  // A comment taken off is not shown: the row leads to its post; an image belongs to no post (E15-16).
  if (notification.type === 'moderation_content_rejected')
    return notification.postId ? `/u/-/${notification.postId}` : null
  if (
    (notification.type === 'topic_transfer_offer' || notification.type === 'topic_owner_assigned') &&
    notification.blogId
  )
    return `/topics/${notification.blogId}/manage`
  // The topic that took the reader's merged one, or the topic that is no longer theirs (E15-12): by its id.
  if (administrationTypes.has(notification.type))
    return notification.blogId ? blogPath({ id: notification.blogId, nickname: null }) : null
  if (notification.postId) {
    const path = `/u/-/${notification.postId}`
    return notification.commentId ? `${path}${commentHash(notification.commentId)}` : path
  }
  const { blogId, nickname } = notification.actor
  return blogId || nickname ? blogPath({ id: blogId ?? '', nickname: nickname ?? null }) : null
}

/**
 * The rows shown and those of the next page, one row per group (E12-03): a group a new notification lifted while the
 * person read on is shown once, where it was first.
 */
export function appendNotifications(
  shown: readonly Notification[],
  next: readonly Notification[],
): Notification[] {
  const keyOf = (n: Notification) => n.group || n.id
  const seen = new Set(shown.map(keyOf))
  return [...shown, ...next.filter((n) => !seen.has(keyOf(n)))]
}
