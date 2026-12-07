// The site's one service worker (ADR-0209): push (utils/push-worker.ts, E12-06) and the offline page
// (utils/shell-worker.ts, E17-03) sent as a script, with the texts of the dictionary it cannot read itself. Its address
// stays as it was when it served push alone: the browsers that subscribed then update to it and keep their subscriptions.
// The script changes only with the code of the two parts and the offline page, not with every release.
import { installPushWorker } from '~/utils/push-worker'
import { installShellWorker } from '~/utils/shell-worker'
import { t } from '~/i18n'
import { offlinePagePath, offlinePageVersion } from '../utils/offline-page'

export default defineEventHandler((event) => {
  setResponseHeader(event, 'content-type', 'text/javascript; charset=utf-8')
  setResponseHeader(event, 'cache-control', 'no-cache')
  const texts = { fallback: t('notifications.push.fallback') }
  const shell = { page: offlinePagePath, version: offlinePageVersion }
  return (
    `'use strict';\n` +
    `(${installPushWorker.toString()})(self, ${JSON.stringify(texts)});\n` +
    `(${installShellWorker.toString()})(self, ${JSON.stringify(shell)});\n`
  )
})
