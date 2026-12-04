// The appeals of moderators' decisions (E15-21, FR-MOD, ADR-0192): the author reads the sanctions of their posts and
// their bans that hold (GET /api/v1/moderation/appeals/mine) and appeals each once (POST /api/v1/moderation/appeals),
// banned or not. Another moderator decides; the outcome is final and comes as a notification. A block on a request of
// an authority is not appealed and is not on the list. The calls need the person's access token, which only the site's
// server holds (ADR-0018), so the browser goes through /bff/appeals (server/routes/bff/appeals*.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'

export type AppealsOutcome = RegistrationOutcome

/** A sanction or a ban that holds, with its appeal if one was filed. */
export type Appealable = components['schemas']['AppealableView']

/** The most characters of an appeal (ModerationDbContext.NoteMaxLength). */
export const appealMaxLength = 1000

/** What the browser sends to appeal: the subject and its id from the list, and the author's words. */
export interface AppealInput {
  subject: string
  subjectId: string
  text: string
}

export interface AppealsApi {
  load(): Promise<AppealsOutcome>
  file(input: AppealInput): Promise<AppealsOutcome>
}

const uuid = /^[0-9a-fA-F-]{36}$/

/** Whether `value` is an appeal the site's server passes on; it takes nothing else. */
export function appealInputOf(value: unknown): AppealInput | null {
  if (!value || typeof value !== 'object') return null
  const body = value as Record<string, unknown>
  if (body.subject !== 'sanction' && body.subject !== 'ban') return null
  if (typeof body.subjectId !== 'string' || !uuid.test(body.subjectId)) return null
  if (typeof body.text !== 'string') return null
  return { subject: body.subject, subjectId: body.subjectId, text: body.text }
}

/** The problem of the appeal's words before they are sent, as the API checks them; `null` when they are fine. */
export function appealProblem(text: string): 'missing' | 'long' | null {
  const trimmed = text.trim()
  if (trimmed === '') return 'missing'
  return trimmed.length > appealMaxLength ? 'long' : null
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff). */
export function ownAppeals(client: ApiClient) {
  return {
    load: () => outcome(() => client.GET('/api/v1/moderation/appeals/mine')),
    file: (input: AppealInput) => outcome(() => client.POST('/api/v1/moderation/appeals', { body: input })),
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function appealsApi(): AppealsApi {
  return {
    load: () => bff('GET'),
    file: (input) => bff('POST', input),
  }
}

async function bff(method: 'GET' | 'POST', body?: AppealInput): Promise<AppealsOutcome> {
  try {
    const response = await $fetch.raw('/bff/appeals', { method, body, ignoreResponseError: true })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}
