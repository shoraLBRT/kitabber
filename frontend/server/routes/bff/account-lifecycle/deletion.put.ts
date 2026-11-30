// «Удалить аккаунт» in the settings (E03-11, ADR-0180): PUT /api/v1/account/lifecycle/deletion with the fate of the
// posts and comments and the person's access token (ADR-0018); a validation problem comes back as it is. No session: 401.
import { ownLifecycle } from '~/api/account-lifecycle'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ content?: unknown }>(event)) ?? {}
  const content = typeof body.content === 'string' ? body.content : null
  const result = await ownLifecycle(ownApiClient(event)).requestDeletion(content)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})
