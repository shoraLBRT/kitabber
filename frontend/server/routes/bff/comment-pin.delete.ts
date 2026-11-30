// Taking the pin off a comment (E09-12, ADR-0167), with the person's access token on the server (ADR-0018).
import { pinCommentEvent } from '../../utils/comment-pin'

export default defineEventHandler((event) => pinCommentEvent(event, false))
