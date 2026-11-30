// A fake of the platform for the admin panel's e2e tests (docs/TESTING.md: external services only as fakes). It stands
// for the OpenID Connect provider (ADR-0018) and the few API endpoints of the shell (#160, ADR-0170), with the real
// provider's rules for the client `admin`: its redirect address only, PKCE with S256 only, a code once and only with
// its verifier, rotated refresh tokens, and no code for an account below moderator (`access_denied`). The person
// "signs in" by reaching the authorization endpoint as the role of the `fake_role` cookie (moderator by default).
// `vite preview` forwards the panel's same-origin calls here, as Caddy forwards them to the API on the stand; the
// panel navigates to this origin to sign in and out, as it navigates to the site's. GET /__log tells a test what happened.
import { createHash, randomBytes } from 'node:crypto'
import { createServer } from 'node:http'

const port = Number(process.env.FAKE_PLATFORM_PORT ?? 4175)
const issuer = `http://127.0.0.1:${port}/`
const panel = process.env.FAKE_ADMIN_ORIGIN ?? 'http://127.0.0.1:4174'
const redirectUri = `${panel}/auth/callback`
const accessSeconds = Number(process.env.FAKE_ACCESS_SECONDS ?? 300)

const userRights = ['content.read', 'content.write', 'reactions.set', 'reports.create']
const moderatorRights = [
  ...userRights,
  'reports.handle',
  'accounts.ban',
  'posts.unpublish',
  'posts.delete',
  'feeds.exclude',
  'posts.warn',
  'review.queue',
]
const accounts = {
  user: { id: '0195f3a0-0000-7000-8000-0000000000a1', roles: [], permissions: userRights },
  moderator: {
    id: '0195f3a0-0000-7000-8000-0000000000a2',
    roles: ['moderator'],
    permissions: moderatorRights,
  },
  admin: {
    id: '0195f3a0-0000-7000-8000-0000000000a3',
    roles: ['admin'],
    permissions: [...moderatorRights, 'editorial.publish', 'home.pin', 'roles.manage', 'audit.read'],
  },
}
const codes = new Map() // code -> { challenge, role }
const refreshTokens = new Map() // token -> role
const accessTokens = new Map() // token -> role
const log = { signIns: [], refreshes: 0, revocations: 0, endSessions: [] }

function json(response, status, body) {
  response.writeHead(status, { 'content-type': 'application/json' })
  response.end(JSON.stringify(body))
}

function redirect(response, location) {
  response.writeHead(302, { location })
  response.end()
}

function cookie(request, name) {
  const pair = (request.headers.cookie ?? '').split(/;\s*/).find((p) => p.startsWith(`${name}=`))
  return pair?.slice(name.length + 1)
}

function authorize(request, url, response) {
  const q = url.searchParams
  if (q.get('client_id') !== 'admin' || q.get('redirect_uri') !== redirectUri) {
    return json(response, 400, { error: 'invalid_request' })
  }
  const back = new URL(redirectUri)
  back.searchParams.set('state', q.get('state') ?? '')
  if (
    q.get('response_type') !== 'code' ||
    q.get('code_challenge_method') !== 'S256' ||
    !q.get('code_challenge')
  ) {
    back.searchParams.set('error', 'invalid_request')
    return redirect(response, back.href)
  }
  const role = cookie(request, 'fake_role') ?? 'moderator'
  log.signIns.push(role)
  if (!accounts[role] || accounts[role].roles.length === 0) {
    back.searchParams.set('error', 'access_denied')
    return redirect(response, back.href)
  }
  const code = randomBytes(16).toString('base64url')
  codes.set(code, { challenge: q.get('code_challenge'), role })
  back.searchParams.set('code', code)
  redirect(response, back.href)
}

function issue(response, role) {
  const access = randomBytes(24).toString('base64url')
  const refresh = randomBytes(24).toString('base64url')
  accessTokens.set(access, role)
  refreshTokens.set(refresh, role)
  json(response, 200, {
    token_type: 'Bearer',
    expires_in: accessSeconds,
    access_token: access,
    refresh_token: refresh,
    id_token: `fake.${Buffer.from(role).toString('base64url')}.id`,
  })
}

function token(form, response) {
  if (form.get('client_id') !== 'admin') return json(response, 400, { error: 'invalid_client' })
  if (form.get('grant_type') === 'refresh_token') {
    const role = refreshTokens.get(form.get('refresh_token') ?? '')
    refreshTokens.delete(form.get('refresh_token') ?? '')
    if (!role) return json(response, 400, { error: 'invalid_grant' })
    log.refreshes++
    return issue(response, role)
  }
  const grant = codes.get(form.get('code') ?? '')
  codes.delete(form.get('code') ?? '')
  const verifier = form.get('code_verifier') ?? ''
  if (
    form.get('grant_type') !== 'authorization_code' ||
    form.get('redirect_uri') !== redirectUri ||
    !grant ||
    createHash('sha256').update(verifier).digest('base64url') !== grant.challenge
  ) {
    return json(response, 400, { error: 'invalid_grant' })
  }
  issue(response, grant.role)
}

function account(request) {
  const header = request.headers.authorization ?? ''
  const role = header.startsWith('Bearer ') ? accessTokens.get(header.slice(7)) : undefined
  return role ? accounts[role] : undefined
}

function api(request, url, response) {
  const who = account(request)
  if (!who) return json(response, 401, { title: 'Unauthorized', status: 401 })
  if (url.pathname === '/api/v1/account/roles') {
    return json(response, 200, { roles: who.roles, permissions: who.permissions })
  }
  if (!who.permissions.includes('audit.read')) return json(response, 403, { title: 'Forbidden', status: 403 })
  const at = '2026-11-30T09:15:00Z'
  if (url.pathname === '/api/v1/admin/roles/audit') {
    return json(response, 200, [
      {
        id: 1,
        at,
        actorAccountId: null,
        accountId: accounts.moderator.id,
        role: 'moderator',
        action: 'granted',
        source: 'command',
      },
    ])
  }
  if (url.pathname === '/api/v1/moderation/journal') {
    return json(response, 200, [
      {
        id: 7,
        at,
        actorAccountId: accounts.moderator.id,
        action: 'applied',
        kind: 'unpublish',
        postId: '0195f3a0-0000-7000-8000-00000000b001',
        authorAccountId: accounts.user.id,
        reason: 'spam',
        note: null,
        sanctionId: '0195f3a0-0000-7000-8000-00000000c001',
      },
    ])
  }
  json(response, 404, { title: 'Not Found', status: 404 })
}

function endSession(url, response) {
  const back = url.searchParams.get('post_logout_redirect_uri')
  log.endSessions.push(Object.fromEntries(url.searchParams))
  if (back !== `${panel}/`) return json(response, 400, { error: 'invalid_request' })
  redirect(response, back)
}

function form(request, handle) {
  let body = ''
  request.on('data', (chunk) => (body += chunk))
  request.on('end', () => handle(new URLSearchParams(body)))
}

createServer((request, response) => {
  const url = new URL(request.url ?? '/', issuer)
  if (url.pathname === '/.well-known/openid-configuration') {
    return json(response, 200, {
      issuer,
      authorization_endpoint: `${issuer}connect/authorize`,
      token_endpoint: `${issuer}connect/token`,
      revocation_endpoint: `${issuer}connect/revoke`,
      end_session_endpoint: `${issuer}connect/endsession`,
      code_challenge_methods_supported: ['S256'],
    })
  }
  if (url.pathname === '/connect/authorize') return authorize(request, url, response)
  if (url.pathname === '/connect/token' && request.method === 'POST')
    return form(request, (f) => token(f, response))
  if (url.pathname === '/connect/revoke' && request.method === 'POST') {
    return form(request, (f) => {
      if (refreshTokens.delete(f.get('token') ?? '')) log.revocations++
      response.writeHead(200)
      response.end()
    })
  }
  if (url.pathname === '/connect/endsession') return endSession(url, response)
  if (url.pathname.startsWith('/api/')) return api(request, url, response)
  if (url.pathname === '/__log') return json(response, 200, log)
  if (url.pathname === '/') return json(response, 200, { fake: 'platform' })
  json(response, 404, { error: 'not_found' })
}).listen(port, '127.0.0.1')
