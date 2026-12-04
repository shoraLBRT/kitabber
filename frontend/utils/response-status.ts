// The HTTP status of a page rendered on the server (E02-07, FR-UI, ADR-0057). A page whose content is not there answers
// 404 and draws «не найден» in the central column; a page whose content failed to load answers 500 and draws the
// failure with «Повторить» there, so the shell stays usable and a search engine or a monitor sees the truth. The
// addresses no page takes and errors nobody caught are error.vue's, with the same codes.

/**
 * The status for the answer of a page's lookup (api/*.ts), or `undefined` for 200. A post its author keeps from guests
 * (E04-10, ADR-0128) answers 403; a post its author took off (E07-08, ADR-0155) answers 410, gone, so search engines
 * drop its address; a post blocked on a request of an authority (E15-07, ADR-0191) answers 451.
 */
export function responseStatus(
  lookup: { status: string } | null | undefined,
): 403 | 404 | 410 | 451 | 500 | undefined {
  if (lookup?.status === 'sign-in') return 403
  if (lookup?.status === 'not-found') return 404
  if (lookup?.status === 'gone') return 410
  if (lookup?.status === 'blocked') return 451
  if (lookup?.status === 'error') return 500
  return undefined
}
