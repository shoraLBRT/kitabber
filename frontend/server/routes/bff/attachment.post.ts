// Uploading the file of the editor's «Аудио» and «Файл» blocks (E05-18, ADR-0158) through the media service
// (ADR-0030), as bff/media.post.ts does for a picture: the browser posts the file here, the server streams it on to
// POST /media with the person's access token (ADR-0018, #491). The API checks the type by content and the size.

// The larger of the audio and file limits of the media service (Media:MaxBytes:Audio, 100 MB) with room for the
// multipart framing; the API holds each kind to its own limit.
const maxBytes = 100 * 1024 * 1024 + 64 * 1024

export default defineEventHandler((event) => forwardOwnUpload(event, maxBytes))
