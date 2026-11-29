// What a link pasted into the editor's «Эмбед» block becomes (E05-14, ADR-0140): an embed of the allow list, a card or
// why neither, from GET /editor/embeds and GET /link-preview with the person's access token (ADR-0018).
import { resolveEmbed } from '~/api/embeds'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const url = getQuery(event).url
  if (typeof url !== 'string' || url.trim() === '') return { status: 'invalid' }
  if (!event.context.auth) return { status: 'unauthorized' }
  return await resolveEmbed(ownApiClient(event), url.trim())
})
