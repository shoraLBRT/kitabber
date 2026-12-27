// The API calls of «Пользователи» (#167, ADR-0174): the search and the card of accounts (accounts.view), the personal
// data by need (accounts.private.view), roles (roles.manage), bans (accounts.ban / messages.ban) and the mark of
// authenticity of the blog (blogs.verify, #242). The API checks every right
// again; the panel only hides what the account may not do.
import type { ApiClient, components } from './client'

export type AccountItem = components['schemas']['AdminAccountView']
export type AccountPage = components['schemas']['CursorPageOfAdminAccountView']
export type AccountCard = components['schemas']['AdminAccountCardView']
export type PersonalData = components['schemas']['PersonalDataResponse']
export type SanctionReason = components['schemas']['SanctionReason']

/** The result of a change: ok, or the problem code (or the status when the API gave none). */
export type Outcome = { ok: true } | { ok: false; code: string }

/** The platform roles an admin grants, lowest first (ADR-0168). */
export const assignableRoles = ['moderator', 'editor', 'admin'] as const

/** The kinds of a ban and the right each needs (ADR-0171). */
export const banKinds = [
  { kind: 'general', title: 'Только чтение', permission: 'accounts.ban' },
  { kind: 'messages', title: 'Запрет мессенджера', permission: 'messages.ban' },
] as const

export type BanKind = (typeof banKinds)[number]['kind']

function outcome(response: Response, error: unknown): Outcome {
  if (response.ok) return { ok: true }
  const code = (error as { code?: string } | undefined)?.code
  return { ok: false, code: code ?? String(response.status) }
}

/** One page of the accounts that match the query (all of them, newest first, without one). */
export async function searchAccounts(
  api: ApiClient,
  q: string,
  cursor?: string | null,
): Promise<AccountPage | { error: string }> {
  const { data, error, response } = await api.GET('/api/v1/admin/accounts', {
    params: { query: { q: q || undefined, cursor: cursor ?? undefined, limit: 20 } },
  })
  if (data) return data
  return { error: (error as { code?: string } | undefined)?.code ?? String(response.status) }
}

/** The user card; null when it did not load. */
export async function accountCard(api: ApiClient, id: string): Promise<AccountCard | null> {
  const { data } = await api.GET('/api/v1/admin/accounts/{accountId}', {
    params: { path: { accountId: id } },
  })
  return data ?? null
}

/** The personal data of the account, journaled with the reason; null when the API refused it. */
export async function personalData(api: ApiClient, id: string, reason: string): Promise<PersonalData | null> {
  const { data } = await api.POST('/api/v1/admin/accounts/{accountId}/private', {
    params: { path: { accountId: id } },
    body: { reason },
  })
  return data ?? null
}

/** The reasons of a sanction (ADR-0169); empty when they did not load. */
export async function sanctionReasons(api: ApiClient): Promise<SanctionReason[]> {
  const { data } = await api.GET('/api/v1/moderation/reasons')
  return data ?? []
}

/** The title of a sanction's reason among those read; the code itself while they did not load or it is not there. */
export const reasonTitle = (reasons: SanctionReason[], code: string | null | undefined) =>
  reasons.find((r) => r.code === code)?.title ?? code ?? ''

export async function grantRole(api: ApiClient, id: string, role: string): Promise<Outcome> {
  const { error, response } = await api.PUT('/api/v1/admin/roles/{role}/accounts/{accountId}', {
    params: { path: { role, accountId: id } },
  })
  return outcome(response, error)
}

export async function revokeRole(api: ApiClient, id: string, role: string): Promise<Outcome> {
  const { error, response } = await api.DELETE('/api/v1/admin/roles/{role}/accounts/{accountId}', {
    params: { path: { role, accountId: id } },
  })
  return outcome(response, error)
}

export async function ban(
  api: ApiClient,
  id: string,
  kind: BanKind,
  body: { reason: string; note: string | null; until: string | null },
): Promise<Outcome> {
  const path =
    kind === 'general'
      ? '/api/v1/moderation/accounts/{accountId}/bans/general'
      : '/api/v1/moderation/accounts/{accountId}/bans/messages'
  const { error, response } = await api.PUT(path, { params: { path: { accountId: id } }, body })
  return outcome(response, error)
}

export async function unban(api: ApiClient, id: string, kind: BanKind): Promise<Outcome> {
  const path =
    kind === 'general'
      ? '/api/v1/moderation/accounts/{accountId}/bans/general'
      : '/api/v1/moderation/accounts/{accountId}/bans/messages'
  const { error, response } = await api.DELETE(path, { params: { path: { accountId: id } } })
  return outcome(response, error)
}

export type BlogVerification = components['schemas']['BlogVerificationView']

/**
 * Puts or takes the free mark of authenticity of the personal blog (#242, ADR-0259), an admin's (blogs.verify); the API
 * journals the change with the note. The answer is the blog's mark now, or the problem code.
 */
export async function setVerification(
  api: ApiClient,
  blogId: string,
  verified: boolean,
  note: string | null,
): Promise<{ ok: true; verification: BlogVerification } | { ok: false; code: string }> {
  const { data, error, response } = await api.PUT('/api/v1/admin/blogs/{blogId}/verification', {
    params: { path: { blogId } },
    body: { verified, note },
  })
  if (data) return { ok: true, verification: data }
  return { ok: false, code: (error as { code?: string } | undefined)?.code ?? String(response.status) }
}

// The lines of the sign-in journal in the personal data (E17-06b, ADR-0266), in Russian.
const signInEvents: Record<string, string> = {
  password: 'вход по паролю',
  code: 'вход по коду из письма',
  external: 'вход через',
  password_reset: 'сброс пароля',
  password_change: 'смена пароля',
  sign_out_everywhere: 'выход со всех устройств',
}

/** What a line of the sign-in journal records: «вход через yandex», «сброс пароля»; an unknown event as it came. */
export function signInEventTitle(event: string, provider: string | null): string {
  const title = signInEvents[event] ?? event
  return event === 'external' ? `${title} ${provider ?? '?'}` : title
}
