// Uploading an image from the browser (E04-03: the cropped avatar) through the media service (ADR-0030): the browser
// posts the file here, the server streams it on to POST /media with the person's access token (ADR-0018, #491). The
// API checks the type by content and the size; the answer is the form's outcome.

// The image limit of the media service (Media:MaxBytes:Image) with room for the multipart framing.
const maxBytes = 20 * 1024 * 1024 + 64 * 1024

export default defineEventHandler((event) => forwardOwnUpload(event, maxBytes))
