// Pinning a comment at the top of the post's comments (E09-12, ADR-0167): the browser asks here, and the server pins it
// with the person's access token (it never leaves the server, ADR-0018). The API's status comes back as is: 204, 401,
// 403, 404 or 409.
import { pinCommentEvent } from '../../utils/comment-pin'

export default defineEventHandler((event) => pinCommentEvent(event, true))
