// The Content-Security-Policy of the admin panel (#497, ADR-0141). The panel is a static build with no inline script
// and no third-party origin yet: everything comes from its own origin. nginx.conf sends this very text (a test keeps
// the two equal); `vite preview` sends it too, so the e2e run sees the policy of the stand.
export const adminCsp = [
  "default-src 'self'",
  "script-src 'self'",
  // Vue binds style attributes: inline styles stay allowed (no script runs from CSS).
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  "font-src 'self'",
  "connect-src 'self'",
  "frame-src 'none'",
  "frame-ancestors 'none'",
  "object-src 'none'",
  "base-uri 'self'",
  "form-action 'self'",
].join('; ')
