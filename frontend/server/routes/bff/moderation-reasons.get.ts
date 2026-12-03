// The reasons a topic moderator gives to remove a post from the topic (E11-09, ADR-0186), read with the person's access
// token (ADR-0018).
import { loadSanctionReasons } from '~/api/topic-moderation'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const reasons = await loadSanctionReasons(ownApiClient(event))
  if (!reasons) throw createError({ statusCode: 502, message: 'The reasons could not be read' })
  return reasons
})
