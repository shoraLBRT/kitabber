// The refusals of the antispam (E15-08, E15-23, ADR-0172, ADR-0179): a post or a comment the lists or the check of
// repeats turn down comes back as 422 with a code of the Moderation module and a neutral message in `detail`, which the
// editor and the comment form show as it is instead of their general error.

/** The codes of the refusals (SpamVerdict.SpamRejectedCode and SpamVerdict.DuplicateCode). */
export const antispamCodes: readonly string[] = ['moderation.spam_rejected', 'moderation.duplicate']

/** The server's neutral message of an antispam refusal; `null` for any other answer. */
export function antispamRefusal(status: number, problem: unknown): string | null {
  if (status !== 422) return null
  const { code, detail } = (problem ?? {}) as { code?: unknown; detail?: unknown }
  return typeof code === 'string' &&
    antispamCodes.includes(code) &&
    typeof detail === 'string' &&
    detail.trim()
    ? detail
    : null
}
