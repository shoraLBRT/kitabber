// The API calls of «Обжалования» (#180, ADR-0192): the appeals of moderators' decisions that wait, oldest first, without
// those of the caller's own decisions — an appeal goes to another moderator — under reports.handle. The moderator
// upholds the decision or overturns it, which lifts the sanction or the ban; the outcome is final and the author is
// told by a notification.
import type { ApiClient, components } from './client'
import type { Change } from './topics'

export type Appeal = components['schemas']['AppealView']

/** The most characters of the answer to the author (ModerationDbContext.NoteMaxLength). */
export const answerMaxLength = 1000

/** What was appealed, in words: the kind of the sanction or the ban. */
export const appealKinds: Record<string, string> = {
  feed_exclusion: 'Исключение из лент',
  topic_removal: 'Убран из темы',
  unpublishing: 'Снят с публикации',
  deletion: 'Удаление поста',
  comment_deletion: 'Удаление комментария',
  comment_thread_hiding: 'Скрытие ветки комментариев',
  general: 'Бан',
  messages: 'Запрет сообщений',
}

export const kindTitle = (kind: string) => appealKinds[kind] ?? kind

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const message = Object.values(problem?.errors ?? {})[0]?.[0] ?? problem?.detail
  return { ok: false, code: problem?.code ?? String(response.status), message }
}

/** What a refusal means to the moderator. */
export function refusalText(code: string, message?: string): string {
  switch (code) {
    case 'moderation.appeal_own_decision':
      return 'Это обжалование вашего решения: его рассматривает другой модератор.'
    case 'moderation.appeal_already_decided':
      return 'Обжалование уже рассмотрено, решение окончательное.'
    case 'moderation.appeal_not_found':
      return 'Такого обжалования нет.'
    case 'moderation.outranked':
      return 'Снять этот бан может только модератор выше по роли.'
    case '403':
      return 'Рассматривать обжалования могут только модераторы.'
    default:
      return message ?? 'Не получилось.'
  }
}

/** The appeals that wait for the caller. */
export async function pendingAppeals(api: ApiClient): Promise<Change<Appeal[]>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/appeals')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Decides the appeal for good: `upheld` leaves the decision, `overturned` lifts it. */
export async function decide(
  api: ApiClient,
  appealId: string,
  outcome: 'upheld' | 'overturned',
  answer: string,
): Promise<Change<Appeal>> {
  const trimmed = answer.trim()
  const { data, error, response } = await api.POST('/api/v1/moderation/appeals/{appealId}/decision', {
    params: { path: { appealId } },
    body: { outcome, answer: trimmed || null },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}
