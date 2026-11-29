// Uploading a video for the editor's «Видео» block (E06-14, ADR-0136) through the media service (ADR-0030), as
// bff/media.post.ts does for a picture: the browser posts the file here, the server streams it on to POST /media with
// the person's access token (ADR-0018, #491). The answer carries the start of the video's processing (ADR-0135).

// The video limit of the media service (Media:MaxBytes:Video) with room for the multipart framing.
const maxBytes = 500 * 1024 * 1024 + 64 * 1024

export default defineEventHandler((event) => forwardOwnUpload(event, maxBytes))
