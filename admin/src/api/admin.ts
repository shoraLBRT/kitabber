// The API calls of the panel's shell (#160): the account's rights for the access gate and the two read-only journals.
import type { ApiClient, components } from './client'

export type AccountAccess = components['schemas']['AccountAccessView']
export type RoleAuditLine = components['schemas']['RoleAuditView']
export type ModerationJournalLine = components['schemas']['JournalEntryView']

/** The signed-in account's roles and rights (ADR-0168); null when the API did not answer them. */
export async function accountAccess(api: ApiClient): Promise<AccountAccess | null> {
  const { data } = await api.GET('/api/v1/account/roles')
  return data ?? null
}

/** The newest lines of the role journal (audit.read). */
export async function roleAudit(api: ApiClient, limit = 50): Promise<RoleAuditLine[] | null> {
  const { data } = await api.GET('/api/v1/admin/roles/audit', { params: { query: { limit } } })
  return data ?? null
}

/** The newest lines of the moderators' journal (audit.read, ADR-0169). */
export async function moderationJournal(api: ApiClient, limit = 50): Promise<ModerationJournalLine[] | null> {
  const { data } = await api.GET('/api/v1/moderation/journal', { params: { query: { limit } } })
  return data ?? null
}
