// Starting or going on with the import of a channel (E19-20, ADR-0241): POST …/channels/{channel}/import. The body's
// choices for a new import (#660, ADR-0247) are passed on when they have the right shape: `since` a moment, `copyMedia`
// and `includeReposts` and `importComments` (#677) true or false; anything else is a 400 here.
import type { ChannelImportChoices } from '~/api/telegram-channels'

export default defineEventHandler(async (event) => {
  const body = (await readBody<Record<string, unknown> | null>(event).catch(() => null)) ?? {}
  const { since, copyMedia, includeReposts, importComments } = body
  const flag = (value: unknown) => value === undefined || value === null || typeof value === 'boolean'
  const moment =
    since === undefined || since === null || (typeof since === 'string' && !Number.isNaN(Date.parse(since)))
  if (!moment || !flag(copyMedia) || !flag(includeReposts) || !flag(importComments))
    throw createError({
      statusCode: 400,
      message: 'since is a moment, copyMedia, includeReposts and importComments are true or false',
    })
  const choices: ChannelImportChoices = {
    since: (since as string | null | undefined) ?? null,
    copyMedia: (copyMedia as boolean | null | undefined) ?? null,
    includeReposts: (includeReposts as boolean | null | undefined) ?? null,
    importComments: (importComments as boolean | null | undefined) ?? null,
  }
  return answerTelegramChannels(event, (api, channel) => api.startImport(channel, choices))
})
