// The answer to a proposal of a channel's post (E19-10, FR-TG-4, ADR-0243, docs/ui/notifications.md): a new post of the
// author's linked Telegram channel waits as their draft, and its notification offers «Опубликовать», «Править» and
// «Пропустить». «Опубликовать» is one request — the publication of the draft (POST /api/v1/posts/{id}/publish);
// «Пропустить» deletes the draft (DELETE /api/v1/posts/{id}), which the relay remembers, so the post does not come
// back; «Править» opens the editor with the draft. The calls need the person's access token, which only the site's
// server holds (ADR-0018), so the browser goes through /bff/telegram-proposals/{id}
// (server/routes/bff/telegram-proposals/[id].post.ts).
import type { ApiClient } from './client'
import { antispamRefusal } from './antispam'
import { draftEditorPath } from './drafts'
import { outcome, type RegistrationOutcome } from './registration'
import { restrictedCode } from './restrictions'
import { t } from '../i18n'

export type ProposalOutcome = RegistrationOutcome

export const proposalActions = ['publish', 'skip'] as const
export type ProposalAction = (typeof proposalActions)[number]

export interface TelegramProposalsApi {
  answer(postId: string, action: ProposalAction): Promise<ProposalOutcome>
}

/** The API calls with the person's token: the site's server makes them. */
export function ownTelegramProposals(client: ApiClient) {
  return {
    answer: (id: string, action: ProposalAction) =>
      action === 'publish'
        ? outcome(() => client.POST('/api/v1/posts/{id}/publish', { params: { path: { id } } }))
        : outcome(() => client.DELETE('/api/v1/posts/{id}', { params: { path: { id } } })),
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function telegramProposalsApi(): TelegramProposalsApi {
  return {
    answer: async (postId, action) => {
      try {
        const response = await $fetch.raw(`/bff/telegram-proposals/${encodeURIComponent(postId)}`, {
          method: 'POST',
          body: { action },
          ignoreResponseError: true,
        })
        return { status: response.status, body: response._data }
      } catch {
        return { status: 0 }
      }
    },
  }
}

/** «Править»: the editor with the draft the channel's post made (ADR-0242). */
export const proposalEditorPath = draftEditorPath

/** Whether the answer was taken: the post published, or the draft deleted. */
export function isAnswered(result: ProposalOutcome): boolean {
  return result.status >= 200 && result.status < 300
}

/** Whether the proposal is no longer there to answer: answered in another tab, or the draft deleted. */
export function isGone(result: ProposalOutcome): boolean {
  return result.status === 404
}

/**
 * Why an answer was not taken, in the person's words: the post fails the checks of publishing and needs the editor, the
 * antispam's own message, a moderator's hold, a ban, an unconfirmed email, the session ended or a failure.
 */
export function proposalError(result: ProposalOutcome): string {
  const code = ((result.body ?? {}) as { code?: unknown }).code
  if (result.status === 401) return t('settings.sessionEnded')
  if (result.status === 404) return t('telegramProposal.gone')
  if (result.status === 400) return t('telegramProposal.invalid')
  if (result.status === 403 && code === 'email_not_confirmed') return t('telegramProposal.emailNotConfirmed')
  if (result.status === 403 && code === restrictedCode) return t('telegramProposal.restricted')
  if (result.status === 409) return t('telegramProposal.held')
  return antispamRefusal(result.status, result.body) ?? t('telegramProposal.failed')
}
