// Whether the own blog may take a nickname, asked as the person types it in the blog settings (#415, ADR-0090): the
// server asks GET /profiles/me/nickname/check with the person's access token (ADR-0018). A failure, a limit and an
// expired session are an answer of their own, not an error status: the save checks the nickname anyway.
import { checkOwnNickname, type NicknameCheck } from '~/api/profiles'

export default defineEventHandler(async (event): Promise<NicknameCheck> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { nickname } = getQuery(event)
  if (typeof nickname !== 'string' || !event.context.auth) return { status: 'error' }
  return checkOwnNickname(ownApiClient(event), nickname)
})
