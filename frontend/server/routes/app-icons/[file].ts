// The icons of the installed app (E17-03, ADR-0209): /app-icons/<size>.png, the mark of brand.json drawn once for the life
// of the server (server/utils/share-image.ts).
import { appIconPath, appIconSizes } from '~/utils/web-manifest'
import { drawAppIcon } from '../../utils/share-image'

const drawn = new Map<number, Buffer>()

export default defineEventHandler((event) => {
  const size = appIconSizes.find(
    (size) => appIconPath(size) === `/app-icons/${getRouterParam(event, 'file')}`,
  )
  if (!size) throw createError({ statusCode: 404 })
  let icon = drawn.get(size)
  if (!icon) drawn.set(size, (icon = drawAppIcon(size)))
  setResponseHeader(event, 'content-type', 'image/png')
  setResponseHeader(event, 'cache-control', 'public, max-age=86400')
  return icon
})
