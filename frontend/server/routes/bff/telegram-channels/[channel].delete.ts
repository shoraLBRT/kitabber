// Unlinking a channel of the own blog (E19-20, ADR-0238): DELETE /api/v1/profiles/me/channels/{channel}, with what
// becomes of the carried-over posts (`?posts=keep|hide`, E19-18, ADR-0256).
import { unlinkedPostsOf } from '~/api/telegram-channels'

export default defineEventHandler((event) =>
  answerTelegramChannels(event, (api, channel) =>
    api.unlink(channel, unlinkedPostsOf(getQuery(event).posts)),
  ),
)
