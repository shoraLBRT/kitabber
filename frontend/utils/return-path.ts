/**
 * Where to send the person on after signing in or the onboarding: a path of this site only. Anything else — another
 * origin, a protocol-relative `//host`, a backslash or a tab trick — falls back to the home page, so neither can become
 * an open redirect. The check is made on the resolved path as well: `/.//host` resolves to `//host`.
 */
export function localPath(value: unknown): string {
  if (typeof value !== 'string' || !value.startsWith('/') || /[\\\s]/.test(value)) return '/'
  if (value.startsWith('//')) return '/'
  const parsed = new URL(value, 'http://site.invalid')
  if (parsed.origin !== 'http://site.invalid' || parsed.pathname.startsWith('//')) return '/'
  return parsed.pathname + parsed.search + parsed.hash
}
