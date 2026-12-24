// The moderators' journal in «Журнал» (#177, ADR-0189): filters by actor, action, kind and period, pages older than the
// last line read, and each line in words. The journal is read-only: the API has no address that changes it.
import type { ApiClient } from './client'
import type { operations } from './schema'
import type { ModerationJournalLine } from './admin'
import { spamListLine } from './antispam'

/** How many lines one page shows. */
export const journalPageSize = 50

/** What the reader filters the journal by; empty strings mean «any». Dates are days in Moscow time, `YYYY-MM-DD`. */
export interface JournalFilters {
  actorId: string
  action: string
  kind: string
  from: string
  to: string
}

export const noFilters = (): JournalFilters => ({ actorId: '', action: '', kind: '', from: '', to: '' })

/** The actions a line records, in words. */
export const journalActions: { code: string; title: string }[] = [
  { code: 'applied', title: 'применено' },
  { code: 'lifted', title: 'снято' },
  { code: 'approved', title: 'одобрено' },
  { code: 'rejected', title: 'удалено' },
  { code: 'hidden', title: 'скрыто' },
]

/** The kinds of the lines, in words, in the order the filter offers them. */
export const journalKinds: { code: string; title: string }[] = [
  { code: 'feed_exclusion', title: 'Исключение из лент' },
  { code: 'topic_removal', title: 'Убран из темы' },
  { code: 'unpublishing', title: 'Снят с публикации' },
  { code: 'deletion', title: 'Удаление поста' },
  { code: 'purge', title: 'Окончательное удаление' },
  { code: 'legal_block', title: 'Скрытие по требованию закона' },
  { code: 'comment_deletion', title: 'Удаление комментария' },
  { code: 'comment_thread_hiding', title: 'Скрытие ветки комментариев' },
  { code: 'topic_pin', title: 'Закреп в теме' },
  { code: 'editorial', title: 'Материал редакции' },
  { code: 'home_pin', title: 'Закреп на главной' },
  { code: 'warning', title: 'Предупреждение от модерации' },
  { code: 'ban_general', title: 'Бан' },
  { code: 'ban_messages', title: 'Запрет сообщений' },
  { code: 'review_post', title: 'Проверка поста' },
  { code: 'review_comment', title: 'Проверка комментария' },
  { code: 'review_image', title: 'Проверка картинки' },
  { code: 'review_message', title: 'Проверка рассылки в сообщениях' },
  { code: 'appeal', title: 'Обжалование' },
  { code: 'antispam_entry', title: 'Списки антиспама' },
  { code: 'antispam_action', title: 'Действие списка антиспама' },
  { code: 'topic_hide', title: 'Тема скрыта' },
  { code: 'topic_show', title: 'Тема показана' },
  { code: 'topic_rename', title: 'Тема переименована' },
  { code: 'topic_merge', title: 'Темы объединены' },
  { code: 'topic_owner', title: 'Смена владельца темы' },
  { code: 'comment_thread_delete', title: 'Ветка удалена автором поста' },
  { code: 'guest_comment_erasure', title: 'Гостевой комментарий удалён по запросу автора' },
  { code: 'blog_verification', title: 'Отметка подлинности блога' },
  { code: 'dictionary_entry', title: 'Справочник' },
]

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const day = /^\d{4}-\d{2}-\d{2}$/

/** What is wrong with the filters before the API is asked; `null` when nothing. */
export function filterProblem(filters: JournalFilters): string | null {
  const actor = filters.actorId.trim()
  if (actor && !uuid.test(actor)) return 'Кто действовал — идентификатор аккаунта целиком.'
  if ((filters.from && !day.test(filters.from)) || (filters.to && !day.test(filters.to)))
    return 'Неверная дата.'
  if (filters.from && filters.to && filters.to < filters.from) return 'Конец периода раньше начала.'
  return null
}

// The start of a Moscow day (UTC+3, no daylight saving) as an instant; `shift` days later.
function moscowDay(value: string, shift = 0): string {
  const start = new Date(`${value}T00:00:00+03:00`)
  start.setUTCDate(start.getUTCDate() + shift)
  return start.toISOString()
}

type JournalQuery = NonNullable<operations['ListModerationJournal']['parameters']['query']>

/** The query of the API for the filters: the period runs from the start of `from` to the end of `to`, inclusive. */
export function journalQuery(filters: JournalFilters, before?: number): JournalQuery {
  const query: JournalQuery = { limit: journalPageSize + 1 }
  if (filters.actorId.trim()) query.actorId = filters.actorId.trim()
  if (filters.action) query.action = filters.action
  if (filters.kind) query.kind = filters.kind
  if (filters.from) query.from = moscowDay(filters.from)
  if (filters.to) query.to = moscowDay(filters.to, 1)
  if (before !== undefined) query.before = before
  return query
}

/** A page of the journal: its lines and whether older ones are there; `null` when the API refused it. */
export async function journalPage(
  api: ApiClient,
  filters: JournalFilters,
  before?: number,
): Promise<{ lines: ModerationJournalLine[]; more: boolean } | null> {
  const { data } = await api.GET('/api/v1/moderation/journal', {
    params: { query: journalQuery(filters, before) },
  })
  if (!data) return null
  return { lines: data.slice(0, journalPageSize), more: data.length > journalPageSize }
}

const title = (list: { code: string; title: string }[], code: string) =>
  list.find((x) => x.code === code)?.title ?? code

/** The directories an administrator edits (ADR-0176, ADR-0260), as a line of `dictionary_entry` names them in its reason. */
const dictionaries: Record<string, string> = {
  reactions: 'Реакции',
  achievements: 'Ачивки',
  topic_stop_words: 'Стоп-лист тем',
}

/** Whether the reason of a line is a reason of the moderator, not the list or the directory it is about. */
export const hasReason = (line: ModerationJournalLine) =>
  !!line.reason && !line.kind.startsWith('antispam_') && line.kind !== 'dictionary_entry'

/** Whether the note of a line is to be shown apart: the lists of the antispam carry it in their words already. */
export const hasNote = (line: ModerationJournalLine) => !!line.note && !line.kind.startsWith('antispam_')

/** The ground of a legal block put (ADR-0191): «Роскомнадзор · Требование № 1»; `null` for every other line. */
export const groundText = (line: ModerationJournalLine): string | null =>
  line.authority ? [line.authority, line.document].filter(Boolean).join(' · ') : null

/** What a line records, in words: «Бан · применено», or the edit of an antispam list as the list sees it. */
export function journalLineText(line: ModerationJournalLine): string {
  const spam = spamListLine(line)
  if (spam) return spam
  if (line.kind === 'dictionary_entry')
    return `Справочник «${dictionaries[line.reason ?? ''] ?? line.reason}» изменён`
  // A decided appeal (#180, ADR-0192): approved overturns the decision, rejected upholds it.
  if (line.kind === 'appeal')
    return line.action === 'approved'
      ? 'Обжалование · решение отменено'
      : 'Обжалование · решение оставлено в силе'
  const kind = title(journalKinds, line.kind)
  return line.kind.startsWith('topic_') && line.kind !== 'topic_pin' && line.kind !== 'topic_removal'
    ? kind
    : `${kind} · ${title(journalActions, line.action)}`
}

/** The object of a line: the comment, the post, the topic or the account it is about, as a short label; `null` for none. */
export function journalObject(line: ModerationJournalLine): string | null {
  const short = (id: string) => id.slice(0, 8)
  if (line.commentId) return `комментарий ${short(line.commentId)}`
  if (line.postId) return `пост ${short(line.postId)}`
  if (line.topicId) return `тема ${short(line.topicId)}`
  if (line.authorAccountId && !/^0{8}-/.test(line.authorAccountId))
    return `аккаунт ${short(line.authorAccountId)}`
  return null
}
