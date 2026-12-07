// Uploading a picture for a private message (E13-04, ADR-0215): like bff/media.post.ts, but to POST /media/private, so
// the picture never gets a public link and no post, comment or profile can use it.

// The image limit of the media service (Media:MaxBytes:Image) with room for the multipart framing.
const maxBytes = 20 * 1024 * 1024 + 64 * 1024

export default defineEventHandler((event) => forwardOwnUpload(event, maxBytes, true))
