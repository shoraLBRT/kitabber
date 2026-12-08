// Autosaving a draft from the editor (E05-22, ADR-0131): the browser sends the text, the topic, the settings of publishing and the revision it was
// written from here, and the server saves it with the person's access token (it never leaves the server, ADR-0018).
// The answer is the editor's outcome (saved with the new revision, a conflict with another tab), not the API's.
import type { PostDocument } from '~/editor/document'
import { commentPolicies } from '~/api/posts'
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
    // The settings of publishing (E05-24, ADR-0150): the cover's file and who may comment; the API checks both.
    cover: text(body.cover),
    comments: commentPolicies.find((policy) => policy === body.comments),
    noIndex: typeof body.noIndex === 'boolean' ? body.noIndex : undefined,
    // The post a new draft replies to (E07-10, ADR-0163); the API checks it and sets it once.
    replyToPostId: text(body.replyToPostId),
  })
})
