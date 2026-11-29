// Autosaving a draft from the editor (E05-22, ADR-0131): the browser sends the text, the topic and the revision it was
// written from here, and the server saves it with the person's access token (it never leaves the server, ADR-0018).
// The answer is the editor's outcome (saved with the new revision, a conflict with another tab), not the API's.
import type { PostDocument } from '~/editor/document'
import { saveDraft } from '~/api/drafts'

const text = (value: unknown) => (typeof value === 'string' && value !== '' ? value : null)
const revision = (value: unknown) => (typeof value === 'number' && Number.isInteger(value) ? value : null)

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const client = ownApiClient(event)
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  return saveDraft(client, {
    draftId: text(body.draftId),
    revision: revision(body.revision),
    title: text(body.title),
    blogId: text(body.blogId),
    toOwnBlog: body.toOwnBlog === true,
    body: body.body as PostDocument,
  })
})
