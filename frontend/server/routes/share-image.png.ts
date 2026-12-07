// The picture of a link to a page without its own (E17-01, ADR-0207): og:image of a post without pictures and of a blog
// or a topic without an avatar. Drawn once for the life of the server (server/utils/share-image.ts).
import { drawShareImage } from '../utils/share-image'

let image: Buffer | undefined

export default defineEventHandler((event) => {
  setResponseHeader(event, 'content-type', 'image/png')
  setResponseHeader(event, 'cache-control', 'public, max-age=86400')
  return (image ??= drawShareImage())
})
