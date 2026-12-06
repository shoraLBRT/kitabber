// The service worker of browser push (E12-06, ADR-0200): utils/push-worker.ts sent as a script, with the texts of the
// dictionary it cannot read itself. The page registers it only after the person pressed «Включить».
import { installPushWorker } from '~/utils/push-worker'
import { t } from '~/i18n'

export default defineEventHandler((event) => {
  setResponseHeader(event, 'content-type', 'text/javascript; charset=utf-8')
  setResponseHeader(event, 'cache-control', 'no-cache')
  const texts = { fallback: t('notifications.push.fallback') }
  return `'use strict';\n(${installPushWorker.toString()})(self, ${JSON.stringify(texts)});\n`
})
