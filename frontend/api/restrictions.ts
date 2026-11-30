// The bans that hold on the signed-in person (E15-05, FR-MOD, ADR-0171): the shell shows «Аккаунт ограничен до …:
// причина» and closes the «Написать» buttons while a general ban holds. The call needs the person's access token, which
// only the site's server holds (ADR-0018), so the browser goes through /bff/restrictions.
import type { ApiClient } from './client'
import type { components } from './schema'
import { formatDate, t } from '../i18n'

/** A ban that holds: its kind, its term (`null` for good), the reason and the moderator's words. */
export type AccountRestriction = components['schemas']['AccountRestriction']

/** The problem code of a write refused by a ban (403). */
export const restrictedCode = 'account.restricted'

/** The API call with the person's token: the site's server makes it (server/routes/bff/restrictions.get.ts). */
export function ownRestrictions(client: ApiClient) {
  return {
    async load(): Promise<{ status: number; body?: unknown }> {
      try {
        const { data, response } = await client.GET('/api/v1/moderation/me/restrictions')
        return { status: response.status, body: data }
      } catch {
        return { status: 0 }
      }
    },
  }
}

/** The bans as the browser reads them; a guest or a failed read has none. */
export async function loadRestrictions(): Promise<AccountRestriction[]> {
  try {
    const response = await $fetch.raw<AccountRestriction[]>('/bff/restrictions', {
      ignoreResponseError: true,
    })
    return response.status === 200 && Array.isArray(response._data) ? response._data : []
  } catch {
    return []
  }
}

/** The general ban, which leaves the person only reading; `null` when there is none. */
export function generalRestriction(restrictions: readonly AccountRestriction[]): AccountRestriction | null {
  return restrictions.find((r) => r.kind === 'general') ?? null
}

/** The term in words: «до 7 декабря 2026 г., 12:00» or «навсегда». */
export function termText(until: string | null | undefined): string {
  return until
    ? t('restrictions.until', {
        date: formatDate(until, {
          day: 'numeric',
          month: 'long',
          year: 'numeric',
          hour: '2-digit',
          minute: '2-digit',
        }),
      })
    : t('restrictions.forGood')
}

/**
 * The banner's line: «Аккаунт ограничен до 7 декабря 2026 г., 12:00: Спам и обман. Рассылка» for a general ban,
 * «Сообщения закрыты навсегда: …» for a messaging ban.
 */
export function restrictionText(restriction: AccountRestriction): string {
  const reason = restriction.note
    ? `${restriction.reasonTitle}. ${restriction.note}`
    : restriction.reasonTitle
  const key = restriction.kind === 'general' ? 'restrictions.general' : 'restrictions.messages'
  return t(key, { term: termText(restriction.until), reason })
}
