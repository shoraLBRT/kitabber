// A fake of the platform API for the e2e tests (docs/TESTING.md: external services only as fakes), as far as the
// realtime channel needs it (E01-11, ADR-0019): POST /api/v1/realtime/tickets trades a bearer token for a hub ticket,
// and /hubs/realtime speaks the SignalR JSON protocol over long polling (negotiate, poll, send, close) to holders of
// a ticket it issued. Control for the tests: GET /__realtime (tickets and connections), POST /__realtime/drop (breaks
// every open connection, as a restart of the API would), POST /__realtime/push (sends an event to every connection).
// Tests run in parallel, so each marks its browser with an `x-e2e-client` header and reads only its own connections
// (`?client=`).
// Registration (E03-01): POST /api/v1/registration, /{id}/code and /{id}/confirmation with the API's answers; the
// confirmation sets the provider's session cookie. The "letters" with the codes are read with GET /__letters?to=
// (the backend tests read the real ones from Mailpit). The resend timer is FAKE_RESEND_SECONDS (default 60), short
// in the e2e run; the address taken@example.com is already taken.
// Sign-in (E03-02): POST /api/v1/sign-in/password, /code and /code/{id}/confirmation; see signIn below. The captcha
// (E03-12): GET /api/v1/sign-in/captcha. External providers (#91): GET /api/v1/sign-in/external…; see externalSignIn.
// Password (E03-05): POST /api/v1/password-reset and /{id}/confirmation, PUT /api/v1/account/password.
// Email (E03-06): GET/PUT /api/v1/account/email and POST /api/v1/account/email/confirmation; see accountEmailRoute.
// Devices (E03-09): GET /api/v1/account/sessions, DELETE /{id}, POST /sign-out-others; see accountSessionsRoute.
// Sign-in journal (E17-06b): GET /api/v1/account/sign-ins; see accountSignInsRoute.
// Freezing and deletion (E03-11): GET /api/v1/account/lifecycle, PUT/DELETE /freeze and /deletion; see
// accountLifecycleRoute.
import { randomBytes, randomUUID } from 'node:crypto'
import { createServer } from 'node:http'

const port = Number(process.env.FAKE_API_PORT ?? 3102)
const hub = '/hubs/realtime'
const separator = '\u001e'
const tickets = new Map() // ticket -> bearer token it was bought with
const connections = new Map() // connection token -> connection
const funnelSteps = [] // E17-09: the funnel steps passed on by the site's server
const registrations = new Map() // registration id -> { email, code, sentAt, confirmed }
const letters = [] // { to, code }
const resendSeconds = Number(process.env.FAKE_RESEND_SECONDS ?? 60)

const cors = {
  'access-control-allow-headers':
    'authorization, content-type, x-requested-with, x-signalr-user-agent, x-e2e-client, x-fake-account, x-forwarded-for, traceparent',
  'access-control-allow-methods': 'GET, POST, PATCH, DELETE, OPTIONS',
  'access-control-allow-credentials': 'true',
}

function newCode() {
  return String(Math.floor(Math.random() * 1_000_000)).padStart(6, '0')
}

function sendCode(id, registration) {
  registration.code = newCode()
  registration.sentAt = Date.now()
  letters.push({ to: registration.email, code: registration.code })
  return { registrationId: id, resendAfterSeconds: resendSeconds }
}

function resendLeft(registration) {
  return Math.ceil((registration.sentAt + resendSeconds * 1000 - Date.now()) / 1000)
}

function tooSoon(response, seconds) {
  response.setHeader('retry-after', String(seconds))
  response.setHeader('access-control-expose-headers', 'retry-after')
  return send(response, 429, { status: 429, code: 'code_too_soon' })
}

async function registration(request, response, url) {
  if (url.pathname === '/api/v1/registration') {
    const { email = '', password = '' } = JSON.parse((await readBody(request)) || '{}')
    const errors = {}
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email)) errors.email = ['Not an email address.']
    if (password.trim().length < 6) errors.password = ['From 6 to 128 characters.']
    if (Object.keys(errors).length > 0)
      return send(response, 400, { status: 400, code: 'validation_failed', errors })
    if (email.toLowerCase() === 'taken@example.com')
      return send(response, 409, { status: 409, code: 'email_taken' })
    const id = randomBytes(16)
      .toString('hex')
      .replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/, '$1-$2-$3-$4-$5')
    const entry = { email, password, confirmed: false }
    registrations.set(id, entry)
    return send(response, 202, sendCode(id, entry))
  }
  const [, id, action] = url.pathname.match(/^\/api\/v1\/registration\/([\w-]+)\/(code|confirmation)$/) ?? []
  const entry = registrations.get(id)
  if (action === 'code') {
    if (!entry || entry.confirmed) return send(response, 404, { status: 404, code: 'registration_not_found' })
    const left = resendLeft(entry)
    return left > 0 ? tooSoon(response, left) : send(response, 202, sendCode(id, entry))
  }
  if (action === 'confirmation') {
    const { code = '' } = JSON.parse((await readBody(request)) || '{}')
    if (!entry || entry.confirmed || code !== entry.code)
      return send(response, 400, { status: 400, code: 'confirmation_invalid' })
    entry.confirmed = true
    passwords.set(entry.email.toLowerCase(), entry.password)
    response.setHeader('set-cookie', 'identity.session=fake-session; Path=/; HttpOnly; SameSite=Lax')
    return send(response, 204)
  }
  return send(response, 404, { status: 404, code: 'not_found' })
}

// Sign-in (E03-02): the password of a confirmed registration, or of reader@example.com ("secret-1"); a code to any
// address, as the API sends one to every address it is asked for. Wrong answers are alike for every address.
const passwords = new Map([['reader@example.com', 'secret-1']]) // email -> password of a confirmed account
const signInCodes = new Map() // email -> { id, code, sentAt }
// The captcha (E03-12): after three failed passwords to an address every attempt needs the fake provider's solution,
// until one succeeds. The real thresholds per address and per network are tested by the backend (SignInTests).
const failedPasswords = new Map() // email -> failures
const captchaSolution = 'fake-captcha-solved'

async function signIn(request, response, url) {
  const body = JSON.parse((await readBody(request)) || '{}')
  if (url.pathname === '/api/v1/sign-in/password') {
    const email = String(body.email ?? '').toLowerCase()
    const failures = failedPasswords.get(email) ?? 0
    if (failures >= 3 && body.captcha !== captchaSolution)
      return send(response, 400, { status: 400, code: 'captcha_required' })
    if (!passwords.has(email) || passwords.get(email) !== body.password) {
      failedPasswords.set(email, failures + 1)
      return send(response, 400, { status: 400, code: 'invalid_credentials' })
    }
    failedPasswords.delete(email)
    response.setHeader('set-cookie', 'identity.session=fake-session; Path=/; HttpOnly; SameSite=Lax')
    return send(response, 204)
  }
  if (url.pathname === '/api/v1/sign-in/code') {
    const email = String(body.email ?? '')
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email))
      return send(response, 400, {
        status: 400,
        code: 'validation_failed',
        errors: { email: ['Not an email address.'] },
      })
    const last = signInCodes.get(email.toLowerCase())
    if (last && resendLeft(last) > 0) return tooSoon(response, resendLeft(last))
    const entry = {
      id: randomBytes(16)
        .toString('hex')
        .replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/, '$1-$2-$3-$4-$5'),
      code: newCode(),
      sentAt: Date.now(),
    }
    signInCodes.set(email.toLowerCase(), entry)
    letters.push({ to: email, code: entry.code })
    return send(response, 202, { challengeId: entry.id, resendAfterSeconds: resendSeconds })
  }
  const [, id] = url.pathname.match(/^\/api\/v1\/sign-in\/code\/([\w-]+)\/confirmation$/) ?? []
  const found = [...signInCodes.entries()].find(([, entry]) => entry.id === id)
  if (!found || found[1].code !== body.code)
    return send(response, 400, { status: 400, code: 'confirmation_invalid' })
  signInCodes.delete(found[0])
  response.setHeader('set-cookie', 'identity.session=fake-session; Path=/; HttpOnly; SameSite=Lax')
  return send(response, 204)
}

// External providers (#91): the list of all four; the start shows the fake provider's page with «Разрешить» and
// «Отказать»; its callback sets the provider's session cookie and goes on to returnUrl, or back to the site's /login
// with externalError=denied. The real attempt cookie, state, exchange and account rules are tested by the backend
// (ExternalSignInTests).
const externalIdentities = new Map() // client address -> [{ id, provider, linkedAt }], in the order linked

function identitiesOf(request) {
  const client = clientOf(request)
  if (!externalIdentities.has(client)) externalIdentities.set(client, [])
  return externalIdentities.get(client)
}

function redirect(response, location, cookie) {
  response.writeHead(302, { location, ...(cookie ? { 'set-cookie': cookie } : {}) })
  return response.end()
}

function withError(target, error) {
  return `${target}${target.includes('?') ? '&' : '?'}externalError=${error}`
}

function externalSignIn(request, response, url) {
  if (url.pathname === '/api/v1/sign-in/external')
    return send(
      response,
      200,
      ['yandex', 'vk', 'google', 'telegram'].map((key) => ({ key })),
    )
  const [, provider, callback] =
    url.pathname.match(/^\/api\/v1\/sign-in\/external\/(\w+)(\/callback)?$/) ?? []
  const returnUrl = url.searchParams.get('returnUrl') ?? ''
  const link = url.searchParams.get('link') === 'true'
  if (!provider || !/^https?:\/\//.test(returnUrl)) return send(response, 400, { status: 400 })
  if (!callback) {
    const back = (query) =>
      `/api/v1/sign-in/external/${provider}/callback?${query}&link=${link}&returnUrl=${encodeURIComponent(returnUrl)}`
    return send(
      response,
      200,
      `<!doctype html><html lang="ru"><head><meta charset="utf-8"><title>Фейковый провайдер</title></head><body>` +
        `<h1>Фейковый провайдер «${provider}»</h1><a href="${back('code=ok')}">Разрешить</a> ` +
        `<a href="${back('error=access_denied')}">Отказать</a></body></html>`,
      'text/html; charset=utf-8',
    )
  }
  const failure = link ? returnUrl : `${new URL(returnUrl).origin}/login`
  if (url.searchParams.has('error')) return redirect(response, withError(failure, 'denied'))
  if (!link)
    return redirect(response, returnUrl, 'identity.session=fake-session; Path=/; HttpOnly; SameSite=Lax')
  const identities = identitiesOf(request)
  if (identities.some((i) => i.provider === provider))
    return redirect(response, withError(failure, 'provider_already_linked'))
  identities.push({ id: randomUUID(), provider, linkedAt: new Date().toISOString() })
  return redirect(response, returnUrl)
}

// The linked providers in the settings (#91): GET /api/v1/account/identities and DELETE /{id}. The last way to sign in,
// which the API refuses to unlink, is tested by the backend (ExternalIdentityTests).
function identitiesRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const identities = identitiesOf(request)
  if (request.method === 'GET') return send(response, 200, identities)
  const id = decodeURIComponent(url.pathname.split('/').at(-1))
  if (!identities.some((i) => i.id === id))
    return send(response, 404, { status: 404, code: 'external_identity_not_found' })
  externalIdentities.set(
    clientOf(request),
    identities.filter((i) => i.id !== id),
  )
  return send(response, 204)
}
// Password reset (E03-05): a letter only to an address with a password (see `passwords` above), the same answer for
// every address; the new password replaces the old one and the answer sets the provider's session cookie.
const passwordResets = new Map() // email -> { id, code, sentAt }

async function passwordReset(request, response, url) {
  const body = JSON.parse((await readBody(request)) || '{}')
  if (url.pathname === '/api/v1/password-reset') {
    const email = String(body.email ?? '').toLowerCase()
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email))
      return send(response, 400, {
        status: 400,
        code: 'validation_failed',
        errors: { email: ['Not an email address.'] },
      })
    const last = passwordResets.get(email)
    if (last && resendLeft(last) > 0) return tooSoon(response, resendLeft(last))
    const entry = {
      id: randomBytes(16)
        .toString('hex')
        .replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/, '$1-$2-$3-$4-$5'),
      code: newCode(),
      sentAt: Date.now(),
    }
    passwordResets.set(email, entry)
    if (passwords.has(email)) letters.push({ to: email, code: entry.code })
    return send(response, 202, { resetId: entry.id, resendAfterSeconds: resendSeconds })
  }
  const [, id] = url.pathname.match(/^\/api\/v1\/password-reset\/([\w-]+)\/confirmation$/) ?? []
  if (String(body.password ?? '').trim().length < 6)
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { password: ['From 6 to 128 characters.'] },
    })
  const found = [...passwordResets.entries()].find(([, entry]) => entry.id === id)
  if (!found || !passwords.has(found[0]) || found[1].code !== body.code)
    return send(response, 400, { status: 400, code: 'confirmation_invalid' })
  passwordResets.delete(found[0])
  passwords.set(found[0], body.password)
  response.setHeader('set-cookie', 'identity.session=fake-session; Path=/; HttpOnly; SameSite=Lax')
  return send(response, 204)
}

// Changing the password (E03-05) of the fake provider's account: "wrong-password" is never its current one.
async function changePassword(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const body = JSON.parse((await readBody(request)) || '{}')
  if (String(body.newPassword ?? '').trim().length < 6)
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { newPassword: ['From 6 to 128 characters.'] },
    })
  if (!body.currentPassword || body.currentPassword === 'wrong-password')
    return send(response, 400, { status: 400, code: 'current_password_invalid' })
  return send(response, 204)
}

// The account's email (E03-06): GET/PUT /api/v1/account/email and POST /api/v1/account/email/confirmation with the
// API's answers. Kept per client address (`x-forwarded-for`), as the profile edits are; the fake provider's account
// starts with the confirmed reader@example.com. taken@example.com is another account's, the code goes to the new
// address and, once it is entered, a notice (code null) to the old one.
const accountEmails = new Map() // client address -> { email, confirmedAt, pendingEmail, code }

function accountEmail(request) {
  const client = clientOf(request)
  if (!accountEmails.has(client))
    accountEmails.set(client, {
      email: 'reader@example.com',
      confirmedAt: '2026-11-01T09:00:00Z',
      pendingEmail: null,
      code: null,
    })
  return accountEmails.get(client)
}

function emailView({ email, confirmedAt, pendingEmail }) {
  return { email, confirmedAt, pendingEmail }
}

async function accountEmailRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const entry = accountEmail(request)
  if (request.method === 'GET') return send(response, 200, emailView(entry))
  const body = JSON.parse((await readBody(request)) || '{}')
  if (url.pathname.endsWith('/confirmation')) {
    if (!entry.pendingEmail || !entry.code || body.code !== entry.code)
      return send(response, 400, { status: 400, code: 'confirmation_invalid' })
    letters.push({ to: entry.email, code: null })
    Object.assign(entry, {
      email: entry.pendingEmail,
      confirmedAt: new Date().toISOString(),
      pendingEmail: null,
      code: null,
    })
    return send(response, 204)
  }
  const email = String(body.email ?? '').trim()
  if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email))
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { email: ['Not an email address.'] },
    })
  if (email.toLowerCase() === entry.email.toLowerCase()) return send(response, 204)
  if (email.toLowerCase() === 'taken@example.com')
    return send(response, 409, { status: 409, code: 'email_taken', title: 'Another account has this email.' })
  entry.pendingEmail = email
  entry.code = String(Math.floor(100000 + Math.random() * 900000))
  letters.push({ to: email, code: entry.code })
  return send(response, 202)
}

// The devices of the account (E03-09): GET /api/v1/account/sessions, DELETE /api/v1/account/sessions/{id} and
// POST /api/v1/account/sessions/sign-out-others with the API's answers. Kept per client address (`x-forwarded-for`),
// as the email is: the fake provider's account starts signed in on this device and on two others.
const accountSessions = new Map() // client address -> sessions, the current one first

function sessionsOf(request) {
  const client = clientOf(request)
  if (!accountSessions.has(client))
    accountSessions.set(client, [
      {
        id: randomUUID(),
        device: 'Chrome, Windows',
        createdAt: '2026-11-20T10:00:00Z',
        lastActiveAt: new Date().toISOString(),
        current: true,
      },
      {
        id: randomUUID(),
        device: 'Safari, iOS',
        createdAt: '2026-11-18T08:00:00Z',
        lastActiveAt: '2026-11-25T21:15:00Z',
        current: false,
      },
      {
        id: randomUUID(),
        device: 'Firefox, Linux',
        createdAt: '2026-11-02T12:00:00Z',
        lastActiveAt: '2026-11-10T07:40:00Z',
        current: false,
      },
    ])
  return accountSessions.get(client)
}

// The black list (E11-06, ADR-0091): GET /api/v1/preferences/me/blocks, PUT and DELETE /{accountId}, idempotent.
// Kept per client address; the fake provider's account starts with Борис (whose blog is in `blogs`) blocked.
const seededBlock = '2026-11-25T10:00:00Z'
const blackLists = new Map() // client address -> [{ accountId, blockedAt }], the latest first

function blackListOf(request) {
  const client = clientOf(request)
  if (!blackLists.has(client))
    blackLists.set(client, [{ accountId: '0195f3a0-0000-7000-8000-000000000002', blockedAt: seededBlock }])
  return blackLists.get(client)
}

function blocksRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const list = blackListOf(request)
  if (request.method === 'GET') {
    // Each with the name and the nickname of its blog (#724), so the page asks for no profile per account.
    const accounts = list.map((entry) => {
      const blog = blogs.find((item) => item.type === 'personal' && item.owner === entry.accountId)
      const shown = blog ? edited(blog, request) : null
      return { ...entry, name: shown?.name ?? null, nickname: shown?.nickname ?? null }
    })
    return send(response, 200, { accounts, max: 1000 })
  }
  const accountId = decodeURIComponent(url.pathname.split('/').pop() ?? '')
  const rest = list.filter((entry) => entry.accountId !== accountId)
  blackLists.set(
    client,
    request.method === 'PUT' ? [{ accountId, blockedAt: new Date().toISOString() }, ...rest] : rest,
  )
  return send(response, 204)
}

// The authors the feeds and the comments leave out or mark for this reader (ADR-0223): those a test blocked itself. Борис,
// blocked at first for the settings, is not among them, or every signed-in test would lose his posts and comments.
// Without a token the reader is a guest, as for the API.
function blockedAuthors(request) {
  const list = subject(request) ? (blackLists.get(clientOf(request)) ?? []) : []
  return new Set(list.filter((entry) => entry.blockedAt !== seededBlock).map((entry) => entry.accountId))
}

// Hidden from the feeds (E11-07, ADR-0119): GET /api/v1/preferences/me/hidden, GET …/topics/{id}, PUT and DELETE
// …/{posts|topics}/{id}, idempotent. Kept per client address and empty at first; the names come from `posts` and
// `blogs`, and only a topic may be hidden as a topic.
const hiddenLists = new Map() // client address -> { posts: [{ postId, hiddenAt }], topics: [{ blogId, hiddenAt }] }

function hiddenRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  if (!hiddenLists.has(client)) hiddenLists.set(client, { posts: [], topics: [] })
  const lists = hiddenLists.get(client)
  if (url.pathname === '/api/v1/preferences/me/hidden')
    return send(response, 200, {
      posts: lists.posts.map((entry) => {
        const post = posts.find((p) => p.id === entry.postId)
        return { ...entry, title: post?.title ?? null, gone: !post }
      }),
      topics: lists.topics.map((entry) => {
        const topic = blogs.find((b) => b.id === entry.blogId)
        return { ...entry, name: topic?.name ?? null, nickname: topic?.nickname ?? null }
      }),
      max: 1000,
    })
  const [kind, id] = url.pathname.split('/').slice(-2).map(decodeURIComponent)
  const key = kind === 'posts' ? 'postId' : 'blogId'
  if (request.method === 'GET')
    return send(response, 200, { hidden: lists.topics.some((entry) => entry.blogId === id) })
  if (request.method === 'PUT') {
    const known =
      kind === 'posts' ? posts.some((p) => p.id === id) : blogs.some((b) => b.id === id && b.type === 'topic')
    if (!known)
      return send(response, 404, {
        status: 404,
        code: `preferences.${kind === 'posts' ? 'post' : 'topic'}_not_found`,
      })
  }
  const rest = lists[kind].filter((entry) => entry[key] !== id)
  lists[kind] = request.method === 'PUT' ? [{ [key]: id, hiddenAt: new Date().toISOString() }, ...rest] : rest
  return send(response, 204)
}

// The flags of features (E01-14, ADR-0125): GET /api/v1/feature-flags, every flag off as in the catalog of the
// FeatureFlags module. A test switches them for its own client address only: POST /__feature-flags?client=<address>
// with `{ postReport: true }` and the like, so the other tests keep the defaults.
const defaultFeatureFlags = { postReport: false }
const featureFlags = new Map() // client address -> flags set by a test

// The static pages (E15-15, ADR-0178): GET /api/v1/pages/{slug}. «Правила» has a saved text,
// «Правила рекомендаций» the text that comes with the code (ADR-0221, shortened here), the others show the placeholder of
// the Pages module's catalog, as on a stand where the administration has saved nothing yet.
const staticPagePlaceholder =
  'Текст этой страницы ещё готовится. Администрация опубликует его здесь, как только он будет готов.'
const placeholderPage = (slug, title) => ({
  slug,
  title,
  body: staticPagePlaceholder,
  revision: 0,
  updatedAt: null,
  placeholder: true,
})
const staticPages = {
  about: placeholderPage('about', 'О проекте'),
  rules: {
    slug: 'rules',
    title: 'Правила сайта',
    body: '## Общее\nУважайте собеседников.\n\n- Без оскорблений\n- Без спама',
    revision: 3,
    updatedAt: '2026-11-30T10:00:00Z',
    placeholder: false,
  },
  privacy: placeholderPage('privacy', 'Политика конфиденциальности'),
  recommendations: {
    ...placeholderPage('recommendations', 'Правила рекомендаций'),
    body: 'Рекламы в рекомендациях нет.\n\n## Рекомендованные посты\n\n- 3 балла — вы подписаны на тему поста;\n- 3 балла — вы подписаны на автора.',
    placeholder: false,
  },
}

// The bans of the signed-in account (E15-05, ADR-0171): GET /api/v1/moderation/me/restrictions, none by default. A
// test bans its own client address only: POST /__restrictions?client=<address> with the list the API would answer.
const restrictions = new Map() // client address -> bans set by a test

// The appeals of the signed-in account (E15-21, ADR-0192): GET /api/v1/moderation/appeals/mine answers one sanction
// that holds on a post of the account, unpublished for spam, and POST /api/v1/moderation/appeals files its appeal once
// per client address (a second one is 409). Who decides and what the outcome does is tested by the backend
// (AppealApiTests) and the admin panel's e2e.
const appealSanction = {
  subject: 'sanction',
  subjectId: 'a99ea100-0000-7000-8000-000000000001',
  kind: 'unpublishing',
  postId: 'a99ea100-0000-7000-8000-0000000000c1',
  reason: 'spam',
  reasonTitle: 'Спам и обман',
  rule: '4',
  note: 'Реклама',
  until: null,
  appliedAt: '2026-12-01T10:00:00Z',
}
const appeals = new Map() // client address -> the appeal filed

function appealsRoute(request, response, body) {
  if (!bearer(request)) return send(response, 401, { code: 'unauthorized' })
  const client = clientOf(request)
  if (request.method === 'GET')
    return send(response, 200, [{ ...appealSanction, appeal: appeals.get(client) ?? null }])
  const input = JSON.parse(body || '{}')
  if (input.subjectId !== appealSanction.subjectId)
    return send(response, 404, { status: 404, code: 'moderation.appeal_subject_not_found' })
  if (appeals.has(client))
    return send(response, 409, { status: 409, code: 'moderation.appeal_already_filed' })
  const appeal = {
    id: 'a99ea100-0000-7000-8000-0000000000d1',
    subject: input.subject,
    subjectId: input.subjectId,
    kind: appealSanction.kind,
    postId: appealSanction.postId,
    reason: appealSanction.reason,
    authorAccountId: owner,
    text: String(input.text ?? '').trim(),
    filedAt: new Date().toISOString(),
    outcome: null,
    answer: null,
    decidedAt: null,
    note: null,
    until: null,
  }
  appeals.set(client, appeal)
  return send(response, 201, appeal)
}

// The antispam's holds (E15-23a, ADR-0183): none by default. A test holds for its own client address only — POST
// /__held?client=<address> with `{ posts: [ids], comments: [comment views], premoderated: [post ids] }` — and the API
// marks them «на проверке» for their author alone (a premoderated post, ADR-0188, is not found by anyone else):
// GET /api/v1/posts/{id} with `underReview` (and `premoderated`), GET …/comments/mine with the comments in `held`.
// Which posts and comments are held, and for whom, is tested by the backend (AntispamApiTests). A comment written with
// «bit.ly» in its text is answered held, as the default list of shorteners would.
const holds = new Map() // client address -> { posts, comments } set by a test

// The set of reactions (E02-12, ADR-0095): GET /api/v1/reactions/set, the default directory of the Reactions module.
const reactionSet = [
  { code: 'like', title: 'Нравится' },
  { code: 'heart', title: 'Тепло' },
  { code: 'smile', title: 'Улыбка' },
  { code: 'clap', title: 'Браво' },
  { code: 'idea', title: 'Полезно' },
  { code: 'wow', title: 'Удивительно' },
  { code: 'sad', title: 'Грустно' },
]

// The notifications (E12-02, E12-03, ADR-0093, ADR-0122): GET /api/v1/notifications/me?cursor=, GET …/unread,
// POST …/read and POST …/read-all. Kept per
// client address; the fake provider's account starts with five from Борис, the newest first, the second and the fifth
// already read, three to a page.
const notificationPageSize = 3
const ownNotifications = new Map() // client address -> notifications, the newest first

function notificationsOf(request) {
  return notificationsAt(clientOf(request))
}

function notificationsAt(client) {
  if (!ownNotifications.has(client)) {
    const actor = {
      accountId: '0195f3a0-0000-7000-8000-000000000002',
      blogId: '0195f3a0-0000-7000-8000-0000000000b2',
      name: 'Борис',
      nickname: 'boris',
      avatarSources: [],
    }
    const post = '0195f3a0-0000-7000-8000-00000000a001'
    const types = ['comment_reply', 'new_subscriber', 'reaction', 'post_comment', 'mention']
    ownNotifications.set(
      client,
      types.map((type, i) => ({
        id: `0195f3a0-0000-7000-8000-00000000e00${i + 1}`,
        type,
        actor,
        postId: type === 'new_subscriber' ? null : post,
        commentId: null,
        reactionKind: type === 'reaction' ? 'like' : null,
        createdAt: new Date(Date.UTC(2026, 10, 26, 12 - i)).toISOString(),
        read: i === 1 || i === 4,
        group: `0195f3a0-0000-7000-8000-00000000e00${i + 1}`,
        // The likes of the post come as one row of ten people (E12-03, ADR-0122).
        actorCount: type === 'reaction' ? 10 : 1,
        threadMuted: ['comment_reply', 'post_comment', 'mention'].includes(type) ? false : null,
      })),
    )
  }
  return ownNotifications.get(client)
}

// As the API (E12-04, ADR-0123): marking rows read tells the address's open tabs `notifications.changed`; a mark
// that changed nothing tells no one.
function markNotificationsRead(address, list, which) {
  const marked = list.filter((n) => !n.read && which(n))
  for (const n of marked) n.read = true
  if (marked.length > 0) tellNotificationsChanged(address)
}

function tellNotificationsChanged(address) {
  const event = {
    topic: 'account:0195f3a0-0000-7000-8000-000000000001',
    type: 'notifications.changed',
    data: null,
  }
  for (const connection of connections.values())
    if (connection.open && connection.address === address)
      enqueue(connection, { type: 1, target: 'Receive', arguments: [event] })
}

// Control for the tests: POST /__notification-arrival with the client address in `x-forwarded-for` puts a new unread
// reply from Борис on top of that address's notifications and tells its tabs, as the workers host would.
function notificationArrival(request) {
  const list = notificationsOf(request)
  list.unshift({
    ...list[0],
    id: randomUUID(),
    type: 'comment_reply',
    reactionKind: null,
    createdAt: new Date().toISOString(),
    read: false,
    group: randomUUID(),
    actorCount: 1,
  })
  tellNotificationsChanged(clientOf(request))
  return { unread: list.filter((n) => !n.read).length }
}

// Control for the tests (E19-10, ADR-0243, e2e/telegram-proposal.spec.ts): POST /__telegram-proposal with the client
// address in `x-forwarded-for` makes a new post of the signed-in person's channel a draft of theirs and puts its row
// from «Telegram» on top of that address's notifications, as the relay and the workers host would. Publishing or
// deleting the draft takes the row away, as TelegramPostProposalSettled does.
function telegramProposal(request) {
  const list = notificationsOf(request)
  const own = blogs[0]
  const id = randomUUID()
  const now = new Date().toISOString()
  written.set(id, {
    ...arabicPost,
    id,
    blogId: own.id,
    authorAccountId: own.owner,
    title: null,
    body: { version: 1, blocks: [{ id: 'p1', type: 'paragraph', data: { text: 'Черенкуем смородину.' } }] },
    status: 'draft',
    createdAt: now,
    updatedAt: now,
    publishedAt: null,
    revision: 1,
  })
  list.unshift({
    id: randomUUID(),
    type: 'telegram_post_proposal',
    actor: {
      accountId: own.owner,
      blogId: own.id,
      name: own.name,
      nickname: own.nickname,
      avatarSources: [],
    },
    postId: id,
    commentId: null,
    reactionKind: null,
    blogId: own.id,
    createdAt: now,
    read: false,
    group: randomUUID(),
    actorCount: 1,
    moderation: null,
    threadMuted: null,
  })
  tellNotificationsChanged(clientOf(request))
  return { postId: id }
}

function dropTelegramProposal(postId) {
  for (const list of ownNotifications.values()) {
    const at = list.findIndex((n) => n.type === 'telegram_post_proposal' && n.postId === postId)
    if (at >= 0) list.splice(at, 1)
  }
}
// Control for the tests (E19-11b, ADR-0254, e2e/telegram-edit.spec.ts): POST /__telegram-edit with the client address
// in `x-forwarded-for` makes a published post of the signed-in person's channel that they already edited here, offers
// the channel's edit of it and puts the row `telegram_post_edit` from «Telegram» on top of that address's notifications,
// as the relay and the workers host would. With { spam: true } the antispam refuses to apply it (422), and the post's id
// ends in `a42200000422`, for the test to expect the refused request.
// GET, POST …/apply and DELETE /api/v1/posts/{id}/telegram-edit read, apply and dismiss the offer; an answer takes the
// row away, as TelegramPostEditSettled does.
const telegramEdits = new Map() // post id -> { title, body, offeredAt, spam }

function telegramEdit(request, input) {
  const list = notificationsOf(request)
  const own = blogs[0]
  const id = input.spam === true ? `${randomUUID().slice(0, 24)}a42200000422` : randomUUID()
  const now = new Date().toISOString()
  written.set(id, {
    ...arabicPost,
    id,
    blogId: own.id,
    authorAccountId: own.owner,
    title: 'Смородина',
    body: {
      version: 1,
      blocks: [{ id: 'p1', type: 'paragraph', data: { text: 'Свой текст автора о смородине.' } }],
    },
    status: 'published',
    createdAt: now,
    updatedAt: now,
    publishedAt: now,
    revision: 2,
  })
  telegramEdits.set(id, {
    title: 'Смородина из канала',
    body: {
      version: 1,
      blocks: [{ id: 'p1', type: 'paragraph', data: { text: 'Канал: черенкуем в августе.' } }],
    },
    offeredAt: now,
    spam: input.spam === true,
  })
  list.unshift({
    id: randomUUID(),
    type: 'telegram_post_edit',
    actor: {
      accountId: own.owner,
      blogId: own.id,
      name: own.name,
      nickname: own.nickname,
      avatarSources: [],
    },
    postId: id,
    commentId: null,
    reactionKind: null,
    blogId: own.id,
    createdAt: now,
    read: false,
    group: randomUUID(),
    actorCount: 1,
    moderation: null,
    threadMuted: null,
  })
  tellNotificationsChanged(clientOf(request))
  return { postId: id }
}

function settleTelegramEdit(postId) {
  telegramEdits.delete(postId)
  for (const list of ownNotifications.values()) {
    const at = list.findIndex((n) => n.type === 'telegram_post_edit' && n.postId === postId)
    if (at >= 0) list.splice(at, 1)
  }
}

function telegramEditRoute(request, response, id, apply) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const own = written.get(id)
  if (!own || own.authorAccountId !== account)
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const offer = telegramEdits.get(id)
  if (!offer) return send(response, 404, { status: 404, code: 'telegram_edit_not_found' })
  if (request.method === 'GET')
    return send(response, 200, { title: offer.title, body: offer.body, offeredAt: offer.offeredAt })
  if (apply) {
    if (offer.spam)
      return send(response, 422, {
        status: 422,
        code: 'moderation.spam_rejected',
        detail: 'Пост похож на рекламу, опубликовать его нельзя.',
      })
    Object.assign(own, {
      title: offer.title,
      body: structuredClone(offer.body),
      updatedAt: new Date().toISOString(),
      revision: (own.revision ?? 1) + 1,
    })
    recordVersion(own, 'edited')
  }
  settleTelegramEdit(id)
  return send(response, 204)
}

// «Отписаться от треда» (E12-08, ADR-0214): GET, PUT and DELETE /api/v1/notifications/me/muted-threads/{postId}, kept per
// client address; the rows of the post's comments carry the state.
const mutedThreads = new Map() // client address -> Set of post ids

function mutedThreadRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const muted = mutedThreads.get(client) ?? new Set()
  mutedThreads.set(client, muted)
  const post = url.pathname.split('/').at(-1)
  if (request.method === 'PUT') muted.add(post)
  if (request.method === 'DELETE') muted.delete(post)
  for (const row of notificationsOf(request))
    if (row.postId === post && row.threadMuted !== null) row.threadMuted = muted.has(post)
  return send(response, 200, { muted: muted.has(post) })
}

// The unsubscribe links of the mails (E12-08, ADR-0214): a token is `<list>-<anything>`, its undo `undo-<token>`; each
// token has its own state, so a test takes a token nobody else has. No sign-in.
const unsubscribed = new Set() // tokens used

async function unsubscribeRoute(request, response, url) {
  const { token = '' } = JSON.parse((await readBody(request)) || '{}')
  const undo = url.pathname.endsWith('/undo')
  const link = undo ? token.replace(/^undo-/, '') : token
  const [, list] = /^(notifications|digest)-/.exec(link) ?? []
  if (!list || undo !== token.startsWith('undo-'))
    return send(response, 404, { status: 404, code: 'notifications.unsubscribe_link_invalid' })
  if (undo) unsubscribed.delete(link)
  if (undo || url.pathname.endsWith('/check'))
    return send(response, 200, { list, subscribed: !unsubscribed.has(link) })
  const first = !unsubscribed.has(link)
  unsubscribed.add(link)
  return send(response, 200, { list, undo: first ? `undo-${link}` : null })
}

async function notificationsRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const list = notificationsOf(request)
  const unread = () => ({ unread: list.filter((n) => !n.read).length })
  if (url.pathname.endsWith('/unread')) return send(response, 200, unread())
  if (url.pathname.endsWith('/read-all')) {
    markNotificationsRead(clientOf(request), list, () => true)
    return send(response, 200, unread())
  }
  if (url.pathname.endsWith('/read')) {
    const { ids } = JSON.parse((await readBody(request)) || '{}')
    if (!Array.isArray(ids) || ids.length === 0 || ids.length > 100)
      return send(response, 400, { status: 400, code: 'validation_failed', errors: { ids: ['invalid'] } })
    markNotificationsRead(clientOf(request), list, (n) => ids.includes(n.id))
    return send(response, 200, unread())
  }
  // One notification alone (E12-06): what a browser push opens.
  const [, one] = url.pathname.match(/^\/api\/v1\/notifications\/me\/([0-9a-f-]{36})$/) ?? []
  if (one) {
    const found = list.find((n) => n.id === one)
    return found
      ? send(response, 200, { ...found, actorCount: 1 })
      : send(response, 404, { status: 404, code: 'not_found' })
  }
  const cursor = url.searchParams.get('cursor')
  const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
  if (!Number.isInteger(start) || start < 0)
    return send(response, 400, { status: 400, code: 'invalid_cursor' })
  const end = start + notificationPageSize
  const nextCursor = end < list.length ? Buffer.from(String(end)).toString('base64url') : null
  return send(response, 200, { items: list.slice(start, end).map((n) => ({ ...n })), nextCursor })
}

// The dialogs (E13-02, ADR-0202): GET /api/v1/dialogs?q=&cursor= (`q`: a part of the other person's name or
// nickname, E13-07) and GET /api/v1/dialogs/unread. Kept per client address;
// the fake provider's account starts with three dialogs, the latest activity first, two to a page: Борис with two
// unread messages, Вера with one, and Глеб, to whom the account wrote last.
const dialogPageSize = 2
const ownDialogs = new Map() // client address -> dialogs, the latest activity first

function dialogsOf(request) {
  const client = clientOf(request)
  if (!ownDialogs.has(client)) {
    const peers = [
      ['Борис', 'boris', 2, 'Как дела?'],
      ['Вера', 'vera', 1, 'Спасибо за пост!'],
      ['Глеб', 'gleb', 0, 'До встречи'],
    ]
    ownDialogs.set(
      client,
      peers.map(([name, nickname, unread, text], i) => {
        const peer = `0195f3a0-0000-7000-8000-00000000d10${i + 1}`
        const sentAt = new Date(Date.UTC(2026, 11, 6, 12 - i)).toISOString()
        return {
          id: `0195f3a0-0000-7000-8000-00000000d00${i + 1}`,
          peer: { accountId: peer, blogId: null, name, nickname, avatarSources: [] },
          lastMessage: {
            id: `0195f3a0-0000-7000-8000-00000000d20${i + 1}`,
            // Глеб's dialog ends with the account's own message.
            senderAccountId: unread > 0 ? peer : '0195f3a0-0000-7000-8000-0000000000aa',
            text,
            sentAt,
            images: 0,
          },
          unread,
          lastMessageAt: sentAt,
        }
      }),
    )
  }
  return ownDialogs.get(client)
}

function dialogsRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const list = dialogsOf(request)
  if (url.pathname.endsWith('/unread')) {
    const unread = list.reduce((sum, d) => sum + d.unread, 0)
    return send(response, 200, { unread, dialogs: list.filter((d) => d.unread > 0).length })
  }
  const cursor = url.searchParams.get('cursor')
  const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
  if (!Number.isInteger(start) || start < 0)
    return send(response, 400, { status: 400, code: 'invalid_cursor' })
  const q = (url.searchParams.get('q') ?? '').trim().replace(/^@+/, '').toLowerCase()
  const found = list.filter(({ peer }) =>
    [peer.name, peer.nickname].some((text) => (text ?? '').toLowerCase().includes(q)),
  )
  const end = start + dialogPageSize
  const nextCursor = end < found.length ? Buffer.from(String(end)).toString('base64url') : null
  return send(response, 200, { items: found.slice(start, end).map((d) => ({ ...d })), nextCursor })
}
// The dialog screen (E13-03, ADR-0203): GET /api/v1/dialogs/{id}, GET …/{id}/messages?cursor= (newest first, twenty to
// a page), POST …/{id}/messages with `{ text, clientId }` and POST …/{id}/read, on the dialogs above. A message sent
// again with a key already used returns the first one (200), as the API does. Every new message and every read is told
// to the tabs of the client address (`messages.sent`, `dialogs.read`), as the API does to the account's topic.
// Control for the tests: POST /__dialog-arrival with the client address in `x-forwarded-for` and `{ text }` puts a
// message from Борис into his dialog and tells the tabs; POST /__dialog-lose-answers with `{ count }` makes the next
// sends of that address keep the message but lose the answer (the connection breaks), as a network failure would.
// POST /__dialog-refusal with `{ code }` makes the next sends of that address answer 403 with that code, as the API does
// when the recipient blocked the person or narrowed who may write (E13-08, ADR-0204); `{ code: null }` lets them in.
// POST /__dialog-peer-read makes Борис open his dialog (E13-06, ADR-0217): `peerReadUpTo` moves to its last message and the
// tabs get `messages.read`.
const dialogMessagePageSize = 20
const dialogRefusals = new Map() // client address -> the problem code of a refused send
const dialogMessages = new Map() // client address + dialog id -> messages, oldest first
const lostAnswers = new Map() // client address -> sends whose answer is lost

// Seeded and new messages may be changed for a day from now (E13-05): the seeded ones are dated apart from the clock.
const dialogEditing = () => ({
  editedAt: null,
  editableUntil: new Date(Date.now() + 24 * 3600_000).toISOString(),
})

function messagesOfDialog(request, dialog) {
  const key = `${clientOf(request)} ${dialog.id}`
  if (!dialogMessages.has(key)) {
    const last = dialog.lastMessage
    dialogMessages.set(key, [
      { ...last, dialogId: dialog.id, clientId: null, images: [], ...dialogEditing() },
    ])
  }
  return dialogMessages.get(key)
}

function tellDialogEvent(address, type, data) {
  const event = { topic: 'account:0195f3a0-0000-7000-8000-000000000001', type, data }
  for (const connection of connections.values())
    if (connection.open && connection.address === address)
      enqueue(connection, { type: 1, target: 'Receive', arguments: [event] })
}

// The pictures of messages (E13-04, ADR-0215): POST /api/v1/media/private takes a PNG or a JPEG and keeps its bytes with
// the client address that uploaded it, a PNG with the size its header gives; GET /api/v1/dialogs/{id}/images/{image} gives
// the bytes to the signed-in client address whose dialog has the picture, 304 for the tag, 404 to anyone else. The
// re-encoding and who the participants are belong to the backend (MessageImageApiTests, PrivateImageApiTests). POST
// /__dialog-arrival with `{ image: { png, width, height } }` puts a picture from Борис into his dialog; `available: false`
// makes it one a check removed.
const privateImages = new Map() // id -> { client, bytes, contentType, view }

function keepPrivateImage(client, bytes, size, available = true) {
  const id = randomUUID()
  const png = bytes[0] === 0x89
  const view = { id, ...size, available, preview: null }
  privateImages.set(id, { client, bytes, contentType: png ? 'image/png' : 'image/jpeg', view })
  return view
}

async function uploadPrivateImage(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const body = await readBytes(request)
  const start = body.indexOf('\r\n\r\n') + 4
  const bytes = body.subarray(start, body.lastIndexOf('\r\n--'))
  const png = bytes.subarray(1, 4).toString('latin1') === 'PNG'
  if (!png && !(bytes[0] === 0xff && bytes[1] === 0xd8))
    return send(response, 415, { status: 415, code: 'media_type_unsupported' })
  const size = png
    ? { width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20) }
    : { width: 640, height: 480 }
  const view = keepPrivateImage(clientOf(request), bytes, size)
  const createdAt = new Date().toISOString()
  const file = { kind: 'image', contentType: 'image/webp', size: bytes.length, fileName: null, createdAt }
  return send(response, 201, { ...view, ...file })
}

function dialogImage(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, dialogId, id] = /^\/api\/v1\/dialogs\/([0-9a-f-]{36})\/images\/([0-9a-f-]{36})$/.exec(url.pathname)
  const image = privateImages.get(id)
  const kept = dialogMessages.get(`${clientOf(request)} ${dialogId}`) ?? []
  if (!image?.view.available || !kept.some((m) => m.images.some((i) => i.id === id)))
    return send(response, 404, { status: 404, code: 'messages.image_not_found' })
  const headers = { 'cache-control': 'private, no-cache', etag: `"${id}"` }
  if (request.headers['if-none-match'] === headers.etag) {
    response.writeHead(304, headers)
    return response.end()
  }
  response.writeHead(200, {
    ...headers,
    'content-type': image.contentType,
    'content-length': image.bytes.length,
  })
  return response.end(image.bytes)
}

// The row of the list after a new, a changed or a deleted message.
function showLastMessage(request, dialog) {
  const last = messagesOfDialog(request, dialog).at(-1)
  dialog.lastMessage = last
    ? {
        id: last.id,
        senderAccountId: last.senderAccountId,
        text: last.text,
        sentAt: last.sentAt,
        images: last.images.length,
      }
    : null
  if (last) dialog.lastMessageAt = last.sentAt
}

function changeDialogMessage(request, dialog, message, text) {
  Object.assign(message, { text, editedAt: new Date().toISOString() })
  showLastMessage(request, dialog)
  tellDialogEvent(clientOf(request), 'messages.edited', message)
}

function deleteDialogMessage(request, dialog, message) {
  const kept = messagesOfDialog(request, dialog)
  kept.splice(kept.indexOf(message), 1)
  if (message.senderAccountId === dialog.peer.accountId && dialog.unread > 0) dialog.unread -= 1
  showLastMessage(request, dialog)
  tellDialogEvent(clientOf(request), 'messages.deleted', { dialogId: dialog.id, id: message.id })
}

// PATCH and DELETE /api/v1/dialogs/{id}/messages/{message} (E13-05, ADR-0216) for the account's own messages. Control for
// the tests: POST /__dialog-peer-action with the client address and `{ text }` makes Борис change his last message,
// without `text` delete it. The rules of who and when are the backend's (MessageActionApiTests).
async function dialogMessageRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id, messageId] = /^\/api\/v1\/dialogs\/([0-9a-f-]{36})\/messages\/([0-9a-f-]{36})$/.exec(
    url.pathname,
  )
  const dialog = dialogsOf(request).find((d) => d.id === id)
  if (!dialog) return send(response, 404, { status: 404, code: 'messages.dialog_not_found' })
  const message = messagesOfDialog(request, dialog).find((m) => m.id === messageId)
  if (!message) return send(response, 404, { status: 404, code: 'messages.message_not_found' })
  if (message.senderAccountId === dialog.peer.accountId)
    return send(response, 403, { status: 403, code: 'messages.not_author' })
  if (request.method === 'DELETE') {
    deleteDialogMessage(request, dialog, message)
    return send(response, 204)
  }
  const refusal = dialogRefusals.get(clientOf(request))
  if (refusal) return send(response, 403, { status: 403, code: refusal })
  const text = String(JSON.parse((await readBody(request)) || '{}').text ?? '').trim()
  if (text === '' && message.images.length === 0)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { text: ['Empty.'] } })
  changeDialogMessage(request, dialog, message, text)
  return send(response, 200, message)
}

function dialogPeerAction(request, { text }) {
  const dialog = dialogsOf(request).find((d) => d.peer.name === 'Борис')
  const message = messagesOfDialog(request, dialog).findLast(
    (m) => m.senderAccountId === dialog.peer.accountId,
  )
  if (text) changeDialogMessage(request, dialog, message, text)
  else deleteDialogMessage(request, dialog, message)
  return { id: message.id }
}

function addDialogMessage(request, dialog, sender, text, clientId, images = []) {
  const kept = messagesOfDialog(request, dialog)
  // The seeded messages are dated in the future of a test run's clock: a new one comes after them all.
  const after = Date.parse(kept.at(-1)?.sentAt ?? dialog.lastMessageAt) + 1000
  const message = {
    id: randomUUID(),
    dialogId: dialog.id,
    senderAccountId: sender,
    text,
    sentAt: new Date(Math.max(Date.now(), after)).toISOString(),
    clientId,
    images,
    ...dialogEditing(),
  }
  kept.push(message)
  showLastMessage(request, dialog)
  if (sender === dialog.peer.accountId) {
    dialog.unread += 1
    dialog.peerReadUpTo = message.sentAt
  }
  const list = dialogsOf(request)
  list.splice(list.indexOf(dialog), 1)
  list.unshift(dialog)
  tellDialogEvent(clientOf(request), 'messages.sent', message)
  return message
}

function dialogPeerRead(request) {
  const dialog = dialogsOf(request).find((d) => d.peer.name === 'Борис')
  dialog.peerReadUpTo = dialog.lastMessageAt
  const read = { dialogId: dialog.id, readUpTo: dialog.peerReadUpTo }
  tellDialogEvent(clientOf(request), 'messages.read', read)
  return read
}

function dialogArrival(request, input) {
  const dialog = input.from
    ? (dialogWith(request, input.from) ?? makeDialog(request, input.from))
    : dialogsOf(request).find((d) => d.peer.name === 'Борис')
  const images = input.image
    ? [
        keepPrivateImage(
          clientOf(request),
          Buffer.from(input.image.png ?? '', 'base64'),
          { width: input.image.width, height: input.image.height },
          input.image.available ?? true,
        ),
      ]
    : []
  const text = input.text ?? (images.length > 0 ? '' : 'Новое сообщение')
  return addDialogMessage(request, dialog, dialog.peer.accountId, text, null, images)
}

// Writing to a person (#610, ADR-0219): GET /api/v1/dialogs/with/{accountId} and POST …/messages, which makes the dialog
// with its first kept message; there is none with the owners of the blogs at the start. POST /__dialog-arrival with
// `{ from: account }` makes that person write first.
function dialogWith(request, account) {
  return dialogsOf(request).find((d) => d.peer.accountId === account)
}

function makeDialog(request, account) {
  const blog = blogs.find((b) => b.type === 'personal' && b.owner === account)
  if (!blog) return null
  const peer = { accountId: account, blogId: blog.id, name: blog.name, nickname: blog.nickname }
  const dialog = {
    id: randomUUID(),
    peer: { ...peer, avatarSources: [] },
    lastMessage: null,
    unread: 0,
    lastMessageAt: new Date().toISOString(),
  }
  dialogMessages.set(`${clientOf(request)} ${dialog.id}`, [])
  dialogsOf(request).push(dialog)
  return dialog
}

async function dialogWithRoute(request, response, url) {
  const me = subject(request)
  if (!me) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, account, messages] = /^\/api\/v1\/dialogs\/with\/([0-9a-f-]{36})(\/messages)?$/.exec(url.pathname)
  const dialog = dialogWith(request, account)
  if (messages) return sendDialogMessage(request, response, me, dialog, () => makeDialog(request, account))
  return dialog
    ? send(response, 200, dialogView(request, dialog))
    : send(response, 404, { status: 404, code: 'messages.dialog_not_found' })
}

function dialogView(request, dialog) {
  const { id, peer, lastMessageAt } = dialog
  const createdAt = messagesOfDialog(request, dialog)[0]?.sentAt ?? lastMessageAt
  const view = { id, peerAccountId: peer.accountId, createdAt, lastMessageAt }
  return { ...view, peer, peerReadUpTo: dialog.peerReadUpTo ?? null }
}

async function dialogRoute(request, response, url) {
  const me = subject(request)
  if (!me) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id, action] = /^\/api\/v1\/dialogs\/([0-9a-f-]{36})(?:\/(messages|read))?$/.exec(url.pathname)
  const list = dialogsOf(request)
  const dialog = list.find((d) => d.id === id)
  if (!dialog) return send(response, 404, { status: 404, code: 'messages.dialog_not_found' })
  if (!action) return send(response, 200, dialogView(request, dialog))
  if (action === 'read') {
    dialog.unread = 0
    const summary = {
      unread: list.reduce((sum, d) => sum + d.unread, 0),
      dialogs: list.filter((d) => d.unread > 0).length,
    }
    tellDialogEvent(clientOf(request), 'dialogs.read', { dialogId: id, ...summary })
    return send(response, 200, summary)
  }
  if (request.method === 'GET') {
    const newest = [...messagesOfDialog(request, dialog)].reverse()
    const cursor = url.searchParams.get('cursor')
    const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
    if (!Number.isInteger(start) || start < 0)
      return send(response, 400, { status: 400, code: 'invalid_cursor' })
    const end = start + dialogMessagePageSize
    const nextCursor = end < newest.length ? Buffer.from(String(end)).toString('base64url') : null
    return send(response, 200, { items: newest.slice(start, end), nextCursor })
  }
  return sendDialogMessage(request, response, me, dialog)
}

async function sendDialogMessage(request, response, me, existing, make) {
  const input = JSON.parse((await readBody(request)) || '{}')
  const text = String(input.text ?? '').trim()
  const images = (input.images ?? []).map((image) => privateImages.get(image)?.view)
  if ((text === '' && images.length === 0) || images.includes(undefined))
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { text: ['The message is empty.'] },
    })
  const clientId = input.clientId ?? null
  const repeated =
    clientId && existing && messagesOfDialog(request, existing).find((m) => m.clientId === clientId)
  if (repeated) return send(response, 200, repeated)
  const refusal = dialogRefusals.get(clientOf(request))
  if (refusal) return send(response, 403, { status: 403, code: refusal })
  const dialog = existing ?? make()
  if (!dialog) return send(response, 404, { status: 404, code: 'messages.recipient_not_found' })
  const message = addDialogMessage(request, dialog, me, text, clientId, images)
  const lost = lostAnswers.get(clientOf(request)) ?? 0
  if (lost > 0) {
    lostAnswers.set(clientOf(request), lost - 1)
    return request.socket.destroy()
  }
  return send(response, 201, message)
}

// Browser push (E12-06, ADR-0200): GET /api/v1/notifications/push/key gives the fake's public key, as the API with
// Notifications:WebPush:Provider=Fake; POST …/me/push-subscriptions saves a browser per client address, POST …/remove
// deletes it; a subscription without an https: endpoint or keys is the API's 400. The sending itself is the workers'
// and is tested by the backend (WebPushWorkersTests).
const fakeServerPoint =
  'BLHZVX9AzejQt21MqC9Dfm6CnP2JNL9KJ2VC9uGk1bZ6DZKfFZu7yMs8V3R9dpUBNuwcQHG2CxLWtE5BV8QrTsY'
const pushBrowsers = new Map() // client address -> endpoints

async function pushRoute(request, response, url) {
  if (url.pathname === '/api/v1/notifications/push/key')
    return send(response, 200, { publicKey: fakeServerPoint })
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const body = JSON.parse((await readBody(request)) || '{}')
  const endpoints = pushBrowsers.get(clientOf(request)) ?? new Set()
  pushBrowsers.set(clientOf(request), endpoints)
  if (typeof body.endpoint !== 'string' || !body.endpoint.startsWith('https://'))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { endpoint: ['invalid'] } })
  if (url.pathname.endsWith('/remove')) endpoints.delete(body.endpoint)
  else if (!body.keys?.p256dh || !body.keys?.auth)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { keys: ['invalid'] } })
  else endpoints.add(body.endpoint)
  return send(response, 204)
}

// The matrix «событие × канал» (E12-05, ADR-0212): GET and PUT /api/v1/notifications/me/settings, one checkbox at a
// time, kept per client address with the API's defaults. The digest comes only by mail (E12-07, ADR-0213).
const notificationDefaults = {
  comment_replies: { site: true, push: true, mail: true },
  post_comments: { site: true, push: true, mail: false },
  post_replies: { site: true, push: true, mail: true },
  mentions: { site: true, push: true, mail: true },
  co_authors: { site: true, push: true, mail: true },
  subscription_posts: { site: true, push: true, mail: false },
  reactions: { site: true, push: false, mail: false },
  reposts: { site: true, push: false, mail: false },
  subscribers: { site: true, push: false, mail: false },
  topics: { site: true, push: true, mail: true },
  moderation: { site: true, push: true, mail: true },
  digest: { mail: false },
  telegram: { site: true, push: true, mail: false },
  achievements: { site: true, push: false, mail: false },
}
const requiredOnSite = ['co_authors', 'topics', 'moderation', 'telegram']
const notificationChoices = new Map() // client address -> { 'event:channel': enabled }

async function notificationSettingsRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const chosen = notificationChoices.get(clientOf(request)) ?? {}
  if (request.method === 'PUT') {
    const { event, channel, enabled } = JSON.parse((await readBody(request)) || '{}')
    const known = notificationDefaults[event]?.[channel] !== undefined && typeof enabled === 'boolean'
    if (!known || (!enabled && channel === 'site' && requiredOnSite.includes(event)))
      return send(response, 400, { status: 400, code: 'validation_failed', errors: { enabled: ['invalid'] } })
    chosen[`${event}:${channel}`] = enabled
    notificationChoices.set(clientOf(request), chosen)
  }
  return send(response, 200, {
    channels: ['site', 'push', 'mail'],
    events: Object.entries(notificationDefaults).map(([event, defaults]) => ({
      event,
      site: chosen[`${event}:site`] ?? defaults.site ?? false,
      push: chosen[`${event}:push`] ?? defaults.push ?? false,
      mail: chosen[`${event}:mail`] ?? defaults.mail,
      required: requiredOnSite.includes(event) ? ['site'] : [],
      channels: Object.keys(defaults),
    })),
  })
}

// The suggestions of the header's search (E14-02, ADR-0097): GET /api/v1/search/suggestions?q=. Blogs and topics of
// `blogs` whose name or nickname has every word of the query, and the posts below by their title, ignoring case; a
// blank or too long query is the API's 400.
const searchPosts = [
  {
    id: '0195f3a0-0000-7000-8000-00000000a101',
    blogId: '0195f3a0-0000-7000-8000-0000000000b1',
    title: 'Книги для долгой зимы',
    excerpt: 'Пять романов, которые читаются у окна.',
    publishedAt: '2026-11-20T10:00:00Z',
  },
]

function searchSuggestions(response, url) {
  const query = (url.searchParams.get('q') ?? '').trim().split(/\s+/u).filter(Boolean).join(' ')
  if (query === '' || query.length > 100)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { q: ['invalid'] } })
  const words = query.toLowerCase().split(' ')
  const matches = (...texts) => words.every((w) => texts.some((text) => text?.toLowerCase().includes(w)))
  return send(response, 200, {
    query,
    blogs: blogs
      .filter((b) => matches(b.name, b.nickname))
      .slice(0, 4)
      .map((b) => ({ id: b.id, kind: b.type, name: b.name, nickname: b.nickname, avatarSources: [] })),
    posts: searchPosts.filter((p) => matches(p.title)).slice(0, 5),
  })
}

// The results page (E14-03, ADR-0124): GET /api/v1/search/blogs?q=&kind=&offset= and /search/posts?q=&titlesOnly=
// &period=&order=&offset=. Blogs of `blogs` of the kind asked by name, nickname or description, 5 a page, with the
// client's subscriptions marked; the posts below by title and excerpt (the title alone for titlesOnly), 10 a page, the
// period counted back from now, by date the newest first. Twelve «Пазл» posts fill more than a page; the query
// `сбой поиска` fails as an unavailable search engine would; a bad filter is the API's 400.
const day = 24 * 60 * 60 * 1000
const resultPosts = [
  { ...searchPosts[0], ago: 2 * day },
  {
    id: '0195f3a0-0000-7000-8000-00000000a102',
    blogId: '0195f3a0-0000-7000-8000-0000000000b2',
    title: null,
    excerpt: 'Дочитал книги из отпуска, теперь пишу о них.',
    ago: 60 * 60 * 1000,
  },
  {
    id: '0195f3a0-0000-7000-8000-00000000a103',
    blogId: '0195f3a0-0000-7000-8000-0000000000b4',
    title: 'Старые книги на чердаке',
    excerpt: 'Нашёл сундук с изданиями прошлого века.',
    ago: 400 * day,
  },
  ...Array.from({ length: 12 }, (_, n) => ({
    id: `0195f3a0-0000-7000-8000-00000000a2${String(n).padStart(2, '0')}`,
    blogId: '0195f3a0-0000-7000-8000-0000000000b2',
    title: `Пазл номер ${n + 1}`,
    excerpt: 'Собираю по вечерам.',
    ago: (n + 1) * day,
  })),
]

function searchQueryOf(url) {
  return (url.searchParams.get('q') ?? '').trim().split(/\s+/u).filter(Boolean).join(' ')
}

function searchProblem(response, field) {
  return send(response, 400, { status: 400, code: 'validation_failed', errors: { [field]: ['invalid'] } })
}

function searchMatcher(query) {
  const words = query.toLowerCase().split(' ')
  return (...texts) => words.every((w) => texts.some((text) => text?.toLowerCase().includes(w)))
}

// The top of blogs (E14-04, ADR-0206): GET /api/v1/rating/blogs?period=&cursor=, 20 a page. For the month Борис rose
// from the 3rd place, Анна fell from the 1st, «Читатель 3» kept the 3rd and the rest are new, 23 blogs in all; for the
// week Анна is first and new, Борис second as before.
function blogRating(request, response, url) {
  const period = url.searchParams.get('period') ?? 'month'
  if (period !== 'month' && period !== 'week') return searchProblem(response, 'period')
  const reader = subject(request)
  const row = (place, previousPlace, rating, blog) => ({
    place,
    previousPlace,
    rating,
    posts: 2,
    id: blog.id,
    type: 'personal',
    name: blog.name,
    nickname: blog.nickname,
    avatarSources: [],
    subscribed: blog.owner ? subscriptionFields(blog, request).subscribed : false,
    own: Boolean(reader) && blog.owner === reader,
  })
  const [anna, boris] = ['anna', 'boris'].map((nickname) => blogs.find((b) => b.nickname === nickname))
  if (period === 'week') return sendListPage(response, url, [row(1, null, 12, anna), row(2, 2, 7, boris)])
  const readers = Array.from({ length: 21 }, (_, n) =>
    row(n + 3, n === 0 ? 3 : null, 100 - n, {
      id: `0195f3a0-0000-7000-8000-${String(900000000000 + n + 3)}`,
      name: `Читатель ${n + 3}`,
      nickname: `reader${n + 3}`,
    }),
  )
  return sendListPage(response, url, [row(1, 3, 1250, boris), row(2, 1, 340, anna), ...readers])
}

// The widget «Интересные блоги» (E14-07, ADR-0233): GET /api/v1/rating/blogs/interesting gives `offeredBlogs` without the
// client's subscriptions. The rating, the black lists and the cache are the backend's (InterestingBlogsApiTests).
function interestingBlogs(request, response, url) {
  const limit = Number(url.searchParams.get('limit') ?? 5)
  if (!Number.isInteger(limit) || limit < 1 || limit > 10) return searchProblem(response, 'limit')
  return send(response, 200, {
    blogs: offeredBlogs
      .filter((blog) => !subscriptionFields(blog, request).subscribed)
      .slice(0, limit)
      .map(({ id, type, name, nickname }, n) => ({
        id,
        type,
        name,
        nickname,
        avatarSources: [],
        rating: 1200 - n * 300,
      })),
  })
}

function searchResultBlogs(request, response, url) {
  const query = searchQueryOf(url)
  const kind = url.searchParams.get('kind')
  const offset = Number(url.searchParams.get('offset') ?? 0)
  if (query === '' || query.length > 100) return searchProblem(response, 'q')
  if (kind !== 'personal' && kind !== 'topic') return searchProblem(response, 'kind')
  if (query === 'сбой поиска') return send(response, 503, { status: 503, code: 'search_unavailable' })
  const reader = subject(request)
  const matches = searchMatcher(query)
  const found = blogs.filter((b) => b.type === kind && matches(b.name, b.nickname, b.description))
  return send(response, 200, {
    items: found.slice(offset, offset + 5).map((b) => ({
      id: b.id,
      type: b.type,
      name: b.name,
      nickname: b.nickname,
      avatarSources: [],
      subscribed: subscriptionFields(b, request).subscribed,
      own: b.type === 'personal' && Boolean(reader) && b.owner === reader,
    })),
    hasMore: found.length > offset + 5,
  })
}

function searchResultPosts(response, url) {
  const query = searchQueryOf(url)
  const period = url.searchParams.get('period') ?? 'all'
  const order = url.searchParams.get('order') ?? 'relevance'
  const titlesOnly = url.searchParams.get('titlesOnly') === 'true'
  const offset = Number(url.searchParams.get('offset') ?? 0)
  const periods = { all: Infinity, day: day, week: 7 * day, month: 31 * day, year: 365 * day }
  if (query === '' || query.length > 100) return searchProblem(response, 'q')
  if (!(period in periods)) return searchProblem(response, 'period')
  if (order !== 'relevance' && order !== 'date') return searchProblem(response, 'order')
  if (query === 'сбой поиска') return send(response, 503, { status: 503, code: 'search_unavailable' })
  const matches = searchMatcher(query)
  const found = resultPosts
    .filter((p) => (titlesOnly ? matches(p.title) : matches(p.title, p.excerpt)))
    .filter((p) => p.ago <= periods[period])
  if (order === 'date') found.sort((a, b) => a.ago - b.ago)
  const now = Date.now()
  return send(response, 200, {
    items: found.slice(offset, offset + 10).map(({ ago, ...post }) => {
      const blog = blogs.find((b) => b.id === post.blogId)
      return {
        ...post,
        publishedAt: new Date(now - ago).toISOString(),
        blog: blog
          ? { id: blog.id, kind: blog.type, name: blog.name, nickname: blog.nickname, avatarSources: [] }
          : null,
      }
    }),
    hasMore: found.length > offset + 10,
  })
}

function accountSessionsRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const sessions = sessionsOf(request)
  if (request.method === 'GET') return send(response, 200, sessions)
  if (url.pathname.endsWith('/sign-out-others')) {
    accountSessions.set(
      client,
      sessions.filter((s) => s.current),
    )
    signInsOf(request).unshift({
      ...signInsOf(request)[0],
      at: new Date().toISOString(),
      event: 'sign_out_everywhere',
    })
    return send(response, 200, { ended: sessions.length - 1 })
  }
  const id = decodeURIComponent(url.pathname.split('/').at(-1))
  if (!sessions.some((s) => s.id === id && !s.current))
    return send(response, 404, { status: 404, code: 'session_not_found' })
  accountSessions.set(
    client,
    sessions.filter((s) => s.id !== id),
  )
  return send(response, 204)
}

// The account's sign-in journal (E17-06b, ADR-0268): GET /api/v1/account/sign-ins, newest first, kept per client
// address. It starts with this sign-in and a failed password attempt from elsewhere; «Выйти со всех устройств» adds a
// line, as the API's does.
const accountSignIns = new Map() // client address -> lines, newest first

function signInsOf(request) {
  const client = clientOf(request)
  if (!accountSignIns.has(client))
    accountSignIns.set(client, [
      {
        at: new Date().toISOString(),
        event: 'password',
        provider: null,
        succeeded: true,
        network: client,
        device: 'Chrome, Windows',
        userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0 Safari/537.36',
      },
      {
        at: '2026-11-28T03:12:00Z',
        event: 'password',
        provider: null,
        succeeded: false,
        network: '198.51.100.23',
        device: 'Firefox, Linux',
        userAgent: 'Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0',
      },
    ])
  return accountSignIns.get(client)
}

function accountSignInsRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  return send(response, 200, signInsOf(request))
}

// Freezing and deleting the account (E03-11): GET /api/v1/account/lifecycle, PUT/DELETE /freeze and /deletion, kept per
// client address. The waiting period is 30 days, as the API's.
const accountLifecycles = new Map() // client address -> { frozenAt, deletionRequestedAt, erasureAt, content }

async function accountLifecycleRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const state = accountLifecycles.get(client) ?? {
    frozenAt: null,
    deletionRequestedAt: null,
    erasureAt: null,
    content: null,
  }
  const now = new Date()
  if (url.pathname.endsWith('/freeze'))
    state.frozenAt = request.method === 'PUT' ? (state.frozenAt ?? now.toISOString()) : null
  if (url.pathname.endsWith('/deletion') && request.method === 'DELETE')
    Object.assign(state, { deletionRequestedAt: null, erasureAt: null, content: null })
  if (url.pathname.endsWith('/deletion') && request.method === 'PUT') {
    const { content } = JSON.parse((await readBody(request)) || '{}')
    if (content !== 'anonymize' && content !== 'delete')
      return send(response, 400, { status: 400, errors: { content: ['anonymize или delete'] } })
    state.deletionRequestedAt ??= now.toISOString()
    state.erasureAt = new Date(Date.parse(state.deletionRequestedAt) + 30 * 86_400_000).toISOString()
    state.content = content
  }
  accountLifecycles.set(client, state)
  return send(response, 200, state)
}

function send(response, status, body, type = 'application/json') {
  response.writeHead(status, { ...cors, 'content-type': type, 'cache-control': 'no-store' })
  response.end(body === undefined ? undefined : typeof body === 'string' ? body : JSON.stringify(body))
}

function expired(jwt) {
  try {
    const { exp } = JSON.parse(Buffer.from(jwt.split('.')[1] ?? '', 'base64url').toString())
    return typeof exp === 'number' && exp * 1000 <= Date.now()
  } catch {
    return false
  }
}

function bearer(request) {
  const header = request.headers.authorization ?? ''
  return header.startsWith('Bearer ') ? header.slice(7) : ''
}

function readBody(request) {
  return new Promise((resolve) => {
    let body = ''
    request.on('data', (chunk) => (body += chunk))
    request.on('end', () => resolve(body))
  })
}

// As a real hub, a connection gets nothing before its handshake response: no pings and no events, which the hub only
// sends to a connection it has added after the handshake (#578). An event told to an address between the negotiate
// and the handshake (opening /notifications marks rows read at that moment) is not for that tab, as on the server.
function enqueue(connection, message) {
  if (!connection.open || !connection.handshake) return
  connection.queue.push(JSON.stringify(message) + separator)
  flush(connection)
}

function flush(connection) {
  if (!connection.poll) return
  if (!connection.open) {
    send(connection.poll, 204)
    connection.poll = null
    return
  }
  if (connection.queue.length === 0) return
  send(connection.poll, 200, connection.queue.join(''), 'text/plain')
  connection.queue = []
  connection.poll = null
}

function close(connection) {
  connection.open = false
  clearInterval(connection.ping)
  flush(connection)
}

function handleMessages(connection, body) {
  for (const raw of body.split(separator).filter(Boolean)) {
    const message = JSON.parse(raw)
    if (!connection.handshake) {
      connection.handshake = true
      enqueue(connection, {})
    } else if (message.type === 1) {
      if (message.target === 'Subscribe') connection.topics.add(message.arguments[0])
      if (message.target === 'Subscribe' && message.arguments[0].startsWith('presence:'))
        enqueue(connection, {
          type: 1,
          target: 'Receive',
          arguments: [{ topic: message.arguments[0], type: 'presence.changed', data: { online: false } }],
        })
      if (message.target === 'Unsubscribe') connection.topics.delete(message.arguments[0])
      if (message.invocationId)
        enqueue(connection, { type: 3, invocationId: message.invocationId, result: null })
    } else if (message.type === 7) {
      close(connection)
    }
  }
}

// Blogs (E04-02, ADR-0025): GET /api/v1/profiles/{id}, /by-nickname/{nickname} and /me. `anna` belongs to the account
// of the fake provider (FAKE_ACCOUNT there), so a signed-in test is her owner and sees `registeredAt`; `boris` is
// someone else's; one blog has no nickname yet; the nickname `broken` fails as an unavailable API would.
const owner = '0195f3a0-0000-7000-8000-000000000001'
// The blogs of the widget «Интересные блоги» (interestingBlogs below); they have no posts and are nowhere else.
const offeredBlogs = [
  {
    id: '0195f3a0-0000-7000-8000-00000000e001',
    owner: '0195f3a0-0000-7000-8000-00000000e101',
    type: 'personal',
    name: 'Дарья',
    nickname: 'darya',
    description: null,
    registeredAt: '2026-05-02T08:30:00Z',
  },
  {
    id: '0195f3a0-0000-7000-8000-00000000e002',
    owner: '0195f3a0-0000-7000-8000-00000000e102',
    type: 'personal',
    name: 'Егор',
    nickname: 'egor',
    description: null,
    registeredAt: '2026-05-03T08:30:00Z',
  },
]
const blogs = [
  {
    id: '0195f3a0-0000-7000-8000-0000000000b1',
    owner,
    type: 'personal',
    name: 'Анна',
    nickname: 'anna',
    description: 'Пишу о книгах и городах.',
    registeredAt: '2026-03-14T10:00:00Z',
  },
  {
    id: '0195f3a0-0000-7000-8000-0000000000b2',
    owner: '0195f3a0-0000-7000-8000-000000000002',
    type: 'personal',
    name: 'Борис',
    nickname: 'boris',
    description: null,
    registeredAt: '2026-05-01T08:30:00Z',
    // The administration verified Boris (E16-09, ADR-0259): the mark stands beside his name.
    verified: true,
  },
  {
    id: '0195f3a0-0000-7000-8000-0000000000b3',
    owner: '0195f3a0-0000-7000-8000-000000000003',
    type: 'personal',
    name: null,
    nickname: null,
    description: null,
    registeredAt: '2026-06-01T08:30:00Z',
  },
  {
    id: '0195f3a0-0000-7000-8000-0000000000b4',
    owner: '0195f3a0-0000-7000-8000-000000000002',
    type: 'topic',
    name: 'Книги',
    nickname: 'books',
    description: 'Что читать и как читать.',
    // The rules of the topic page and the editor (E11-10, ADR-0197).
    rules: '1. Только о книгах\n2. Без спойлеров в заголовке',
    registeredAt: null,
  },
  // Topics of the topic page (E11-01, ADR-0082): «Наука» has no posts yet, and the feed of «Сбой» fails.
  {
    id: '0195f3a0-0000-7000-8000-0000000000b5',
    owner: '0195f3a0-0000-7000-8000-000000000001',
    type: 'topic',
    name: 'Наука',
    nickname: 'science',
    description: null,
    registeredAt: null,
  },
  {
    id: '0195f3a0-0000-7000-8000-0000000000b6',
    owner: '0195f3a0-0000-7000-8000-000000000001',
    type: 'topic',
    name: 'Сбой',
    nickname: 'outage',
    description: null,
    registeredAt: null,
  },
  ...offeredBlogs,
]

// The first post carries every block type of schema version 1 and a block of an unknown type (E07-03, ADR-0045).
const extraBlocks = {
  '0195f3a0-0000-7000-8000-0000000000c1': [
    { id: 'b2', type: 'header', data: { text: 'Глава первая', level: 2 } },
    {
      id: 'b3',
      type: 'paragraph',
      data: {
        text: 'Текст с <b>жирным</b> и <a href="https://example.org" rel="nofollow ugc noopener noreferrer">ссылкой</a>.',
      },
    },
    { id: 'b4', type: 'header', data: { text: 'Раздел', level: 3 } },
    {
      id: 'b5',
      type: 'list',
      data: { style: 'ordered', items: ['Раз', 'Вложенный', 'Два'], levels: [0, 1, 0] },
    },
    { id: 'b6', type: 'quote', data: { text: 'Краткость — сестра таланта.', caption: 'А. П. Чехов' } },
    { id: 'b7', type: 'delimiter', data: {} },
    { id: 'b8', type: 'gallery', data: {} },
    // A longread's length, so the action panel has a page to stay fixed over (E07-04).
    ...Array.from({ length: 30 }, (_, n) => ({
      id: `p${n}`,
      type: 'paragraph',
      data: {
        text: `Абзац ${n + 1} длинного поста: текст, который читают, прокручивая страницу вниз. ${'Ещё одна фраза абзаца. '.repeat(4)}`,
      },
    })),
  ],
}

// Posts (E07-01, E07-02): GET /api/v1/posts/{id}. The slug is what the API gives (PostSlug); a post without a title has
// none. Two posts of anna (with a title and a short one) and one by boris in the topic `books` (E07-04: its author is
// not the blog).
const posts = [
  ['0195f3a0-0000-7000-8000-0000000000c1', 0, 'Привет, мир', 'privet-mir', 'Первый абзац поста.'],
  ['0195f3a0-0000-7000-8000-0000000000c2', 0, null, null, 'Короткий пост без заголовка.'],
  ['0195f3a0-0000-7000-8000-0000000000c3', 3, 'Книги осени', 'knigi-oseni', 'Что почитать в ноябре. #Книги'],
].map(([id, blog, title, slug, text]) => ({
  id,
  blogId: blogs[blog].id,
  authorAccountId: blogs[blog].owner ?? blogs[1].owner,
  title,
  slug,
  body: { version: 1, blocks: [{ id: 'b1', type: 'paragraph', data: { text } }, ...(extraBlocks[id] ?? [])] },
  status: 'published',
  origin: 'native',
  source: null,
  createdAt: '2026-11-20T10:00:00Z',
  updatedAt: '2026-11-20T10:00:00Z',
  publishedAt: '2026-11-20T10:00:00Z',
  images: {},
  imagePreviews: {},
  viewCount: id.endsWith('c1') ? 1234 : 0,
  // The reading time the server counts (E07-15, ADR-0154): «Привет, мир» is the feed's long read.
  readingMinutes: id.endsWith('c1') ? 4 : 0,
}))

// A post of Arabic quotes (E02-14, ADR-0068): an Arabic block with harakat, an Arabic block with a Russian word, a
// Russian block with an Arabic quote and digits after it, an Arabic quote and list. It stays out of the feed: it is one
// of the `written` posts below (found by its id, no slug), so the seeded feed and blog tests do not see it.
const arabicPost = {
  id: '0195f3a0-0000-7000-8000-0000000000c9',
  blogId: blogs[0].id,
  authorAccountId: blogs[0].owner,
  title: 'Цитаты: «الحمد لله» 2 раза',
  slug: null,
  body: {
    version: 1,
    blocks: [
      { id: 'a1', type: 'paragraph', data: { text: 'بِسْمِ اللَّهِ الرَّحْمَٰنِ الرَّحِيمِ' } },
      { id: 'a2', type: 'paragraph', data: { text: 'قال: «Привет»، ثم ذهب.' } },
      { id: 'a3', type: 'paragraph', data: { text: 'Скажи «<b>سبحان</b> الله» 33 раза, да.' } },
      { id: 'a4', type: 'quote', data: { text: 'العِلْمُ نُورٌ', caption: 'Пословица' } },
      { id: 'a5', type: 'list', data: { style: 'ordered', items: ['واحد', 'اثنان'], levels: [0, 0] } },
    ],
  },
  status: 'published',
  origin: 'native',
  source: null,
  createdAt: '2026-11-20T10:00:00Z',
  updatedAt: '2026-11-20T10:00:00Z',
  publishedAt: '2026-11-20T10:00:00Z',
  images: {},
  viewCount: 0,
}

// A post blocked on a request of an authority (E15-07, ADR-0191): 451 for everyone, naming who asked.
const legalBlockedPostId = '45145145-1451-4451-8451-451451451451'

function post(request, response, url) {
  const [, id] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)$/) ?? []
  if (id === legalBlockedPostId)
    return send(response, 451, { status: 451, code: 'posts.legal_block', authority: 'Роскомнадзор' })
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  const hold = holds.get(clientOf(request))
  const own = found?.authorAccountId === subject(request)
  // A premoderated post (E15-09, ADR-0188) is its author's alone until approved.
  const premoderated = (hold?.premoderated ?? []).includes(found?.id)
  if (premoderated && !own) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  // A post its author took off (E07-08, ADR-0155) is gone for everyone else.
  if (found?.status === 'draft' && found.publishedAt && found.authorAccountId !== subject(request))
    return send(response, 410, { status: 410, code: 'posts.post_unpublished' })
  // A draft is its author's alone (ADR-0029).
  if (found?.status === 'draft' && !own)
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  // The posts of a hidden profile without «Показывать посты всем» are kept from guests (E04-10, ADR-0128).
  const { hiddenProfile, showPostsToEveryone } = privacyOf(request)
  if (found?.authorAccountId === owner && hiddenProfile && !showPostsToEveryone && !subject(request))
    return send(response, 403, { status: 403, code: 'posts.sign_in_required' })
  return found
    ? send(response, 200, {
        ...pinnedView(request, found),
        openGraphImage: openGraphImageOf(found),
        embeddedPosts: embeddedOf(found.body, found.replyToPostId),
        underReview: own && ((hold?.posts ?? []).includes(found.id) || premoderated),
        premoderated: own && premoderated,
        moderationWarning: warningOf(request, found.id),
        ...invitationView(request, found),
      })
    : send(response, 404, { status: 404, code: 'posts.post_not_found' })
}

// The cards of the embedded posts (E05-20, ADR-0160, e2e/embedded-post.spec.ts), as the server draws them: a post it
// does not know is deleted and has no card; one taken off is `unpublished`; any other is shown with its blog.
// The card of the post a reply answers (E07-10, ADR-0163) is among them, by the same rules.
function embeddedOf(body, replyTo = null) {
  const cards = {}
  const ids = (body?.blocks ?? [])
    .filter((block) => block?.type === 'embeddedPost' && typeof block.data?.post === 'string')
    .map((block) => block.data.post)
  for (const id of replyTo ? [...ids, replyTo] : ids) {
    const card = cardOf(id)
    if (card) cards[id] = card
  }
  return cards
}

/** The card of a post as an embedded post (ADR-0160); `null` for a deleted or never published one. */
function cardOf(id) {
  const target = posts.find((item) => item.id === id) ?? written.get(id)
  if (!target || target.deleted) return null
  if (target.status !== 'published') return target.publishedAt ? { id, state: 'unpublished' } : null
  const blog = blogs.find((item) => item.id === target.blogId)
  const card = blog
    ? { id: blog.id, type: blog.type, name: blog.name, nickname: blog.nickname, avatarSources: [] }
    : null
  const text = (target.body?.blocks ?? [])
    .map((item) => (typeof item?.data?.text === 'string' ? item.data.text.replace(/<[^>]*>/g, '') : ''))
    .filter(Boolean)
    .join(' ')
  return {
    id,
    state: 'shown',
    title: target.title,
    slug: target.slug ?? null,
    blog: card,
    author: card,
    image: null,
    excerpt: text.length > 300 ? `${text.slice(0, 300)}…` : text,
    publishedAt: target.publishedAt,
    authorAccountId: target.authorAccountId,
  }
}

// The replies to a post (E07-10, ADR-0163): GET /api/v1/posts/{id}/replies lists the client's own published replies,
// newest first — tests run in parallel against this one fake, so one test's replies stay out of another's list.
function repliesRoute(request, response, postId) {
  const original = posts.find((item) => item.id === postId) ?? written.get(postId)
  if (!original || original.status !== 'published')
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const items = [...written.values()]
    .filter(
      (item) =>
        item.replyToPostId === postId && item.status === 'published' && item.client === clientOf(request),
    )
    .sort((a, b) => (b.publishedAt ?? '').localeCompare(a.publishedAt ?? ''))
    .map((item) => cardOf(item.id))
  return send(response, 200, { items, nextCursor: null, total: items.length })
}

// Taking a post off (E07-08, ADR-0155): POST /api/v1/posts/{id}/unpublish of a written published post by its author
// makes it a draft again with its first date kept, in «Черновики»; a seeded post of another author is refused as by
// the API (posts.not_author), and the seeded posts stay for the other tests.
function unpublishPost(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/unpublish$/) ?? []
  if (posts.some((item) => item.id === id))
    return send(response, 403, { status: 403, code: 'posts.not_author' })
  const existing = written.get(id)
  if (!existing || existing.authorAccountId !== account)
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  if (existing.status === 'published')
    Object.assign(existing, {
      status: 'draft',
      updatedAt: new Date().toISOString(),
      revision: (existing.revision ?? 1) + 1,
    })
  else if (!existing.publishedAt) return send(response, 409, { status: 409, code: 'posts.not_published' })
  return send(response, 200, pinnedView(request, existing))
}

// Pinning (E04-07, ADR-0126): PUT and DELETE /api/v1/posts/{id}/pin of the author's published post in their personal
// blog, with the API's refusals. The pins are kept per client address (`x-forwarded-for`), so parallel tests never see
// each other's: the post carries `pinnedAt` for that client, and the blog's feed shows it first marked `pinned`.
const pins = new Map() // client address -> Map(blog id -> { postId, at })

function pinOf(request, blogId) {
  return pins.get(clientOf(request))?.get(blogId) ?? null
}

function pinnedView(request, found) {
  const pin = pinOf(request, found.blogId)
  // A post a topic moderator removed from the topic (E11-09) is in its author's personal blog for that client.
  const removed = removedFromTopics.get(clientOf(request))?.has(found.id)
  const personal = removed
    ? blogs.find((blog) => blog.type === 'personal' && blog.owner === found.authorAccountId)
    : null
  return {
    ...found,
    blogId: personal?.id ?? found.blogId,
    pinnedAt: !removed && pin?.postId === found.id ? pin.at : null,
  }
}

// The tools of a topic's owner and moderators (E11-09, ADR-0186): PUT and DELETE
// /api/v1/moderation/posts/{id}/topic-pin and POST /api/v1/moderation/posts/{id}/sanctions/topic_removal, for the
// owner and the moderators of the post's topic as the fake's management keeps them per client; GET
// /api/v1/moderation/reasons. The pin shares the per-client pins above. The real rules are the backend's
// (TopicModerationApiTests).
const removedFromTopics = new Map() // client address -> Set(post id)
const sanctionReasons = [
  { code: 'explicit', title: 'Пошлость и откровенный контент' },
  { code: 'abuse', title: 'Оскорбления и травля' },
  { code: 'illegal', title: 'Запрещённое законом' },
  { code: 'spam', title: 'Спам и обман' },
  { code: 'forbidden_promotion', title: 'Пропаганда запретного' },
  { code: 'other', title: 'Другое' },
]

async function moderateTopicPost(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id, what] =
    url.pathname.match(/^\/api\/v1\/moderation\/posts\/([^/]+)\/(topic-pin|sanctions\/topic_removal)$/) ?? []
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  if (!found) return send(response, 404, { status: 404, code: 'moderation.post_not_found' })
  const topic = [...blogs, ...createdTopics].find((blog) => blog.type === 'topic' && blog.id === found.blogId)
  const state = topic ? topicStateOf(request, topic) : null
  if (!state || (state.owner !== account && !state.moderators.includes(account)))
    return send(response, 403, { status: 403, code: 'moderation.not_topic_staff' })
  const client = clientOf(request)
  if (what === 'topic-pin') {
    const own = pins.get(client) ?? new Map()
    if (request.method === 'DELETE') {
      if (own.get(found.blogId)?.postId === found.id) own.delete(found.blogId)
    } else if (own.get(found.blogId)?.postId !== found.id)
      own.set(found.blogId, { postId: found.id, at: new Date().toISOString() })
    pins.set(client, own)
    return send(response, 204)
  }
  const input = JSON.parse((await readBody(request)) || '{}')
  if (!sanctionReasons.some((reason) => reason.code === input.reason))
    return send(response, 400, invalid({ reason: ['Выберите причину из справочника.'] }))
  const removed = removedFromTopics.get(client) ?? new Set()
  removed.add(found.id)
  removedFromTopics.set(client, removed)
  return send(response, 201, { id: found.id, postId: found.id, kind: 'topic_removal', reason: input.reason })
}

function pinPost(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/pin$/) ?? []
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  if (!found || (found.status !== 'published' && found.authorAccountId !== account))
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  if (found.authorAccountId !== account) return send(response, 403, { status: 403, code: 'posts.not_author' })
  const client = clientOf(request)
  const own = pins.get(client) ?? new Map()
  if (request.method === 'DELETE') {
    if (own.get(found.blogId)?.postId === found.id) own.delete(found.blogId)
  } else {
    if (found.status !== 'published')
      return send(response, 409, { status: 409, code: 'posts.pin_not_published' })
    const blog = blogs.find((item) => item.id === found.blogId)
    if (blog?.type !== 'personal' || blog.owner !== account)
      return send(response, 403, { status: 403, code: 'posts.pin_not_own_blog' })
    if (own.get(found.blogId)?.postId !== found.id)
      own.set(found.blogId, { postId: found.id, at: new Date().toISOString() })
  }
  pins.set(client, own)
  return send(response, 200, pinnedView(request, found))
}

// Comments (E09-02, ADR-0048, ADR-0054): GET /api/v1/posts/{postId}/comments and /api/v1/comments/{id}/branch with
// `?levels=`, in the order of the tree, each comment with the number of replies under it at any depth. The titled post
// has two threads, one seven levels deep, and a guest comment; the short one none; the post in the topic a thousand
// (250 threads of four levels, for the test of a big tree). The comments are long past the 15 minutes their author
// may change them in (E09-05): anna's take only «Удалить»; «Вторая ветка» was changed («изменено»).
const editMinutes = 15
const commentPost = (id, postId, parent, n, text, author) => {
  const createdAt = new Date(Date.UTC(2026, 10, 20, 12, 0, n))
  return {
    id,
    postId,
    parentId: parent?.id ?? null,
    depth: (parent?.depth ?? 0) + 1,
    kind: author ? 'native' : 'guest',
    authorAccountId: author ?? null,
    guest: author ? null : { name: 'Гость из канала', url: 'https://t.me/example/1' },
    text,
    createdAt: createdAt.toISOString(),
    editedAt: null,
    editableUntil: author ? new Date(createdAt.getTime() + editMinutes * 60_000).toISOString() : null,
    deleted: false,
    authorBlocked: false,
    attachments: [],
    mentions: {},
  }
}
const commentId = (n) => `0195f3a0-0000-7000-8000-${n.toString(16).padStart(12, '0')}`
const comments = (() => {
  const list = []
  const add = (postId, parent, text, author) => {
    const comment = commentPost(commentId(0xd00000 + list.length), postId, parent, list.length, text, author)
    list.push(comment)
    return comment
  }
  const titledPost = posts[0].id
  const anna = blogs[0].owner
  const boris = blogs[1].owner
  let deep = add(titledPost, null, 'Первый уровень', anna)
  const levelNames = ['Второй', 'Третий', 'Четвёртый', 'Пятый', 'Шестой', 'Седьмой']
  for (const [n, name] of levelNames.entries()) {
    deep = add(titledPost, deep, `${name} уровень`, n % 2 ? anna : boris)
  }
  const second = add(titledPost, null, 'Вторая ветка', boris)
  second.editedAt = new Date(Date.parse(second.createdAt) + 5 * 60_000).toISOString()
  add(titledPost, second, 'Ответ во второй ветке', anna)
  add(titledPost, second, 'Ещё ответ во второй ветке', anna)
  add(titledPost, null, 'Комментарий из обсуждения канала', undefined)
  const bigPost = posts[2].id
  for (let n = 0; n < 250; n++) {
    let parent = null
    for (let level = 0; level < 4; level++) {
      parent = add(bigPost, parent, `Комментарий ${n + 1}.${level + 1}`, level % 2 ? anna : boris)
    }
  }
  // The Arabic post (E02-14): a Russian comment with an Arabic quote and digits after it.
  add(arabicPost.id, null, 'Согласен: «جزاك الله خيرا» 100 раз.', boris)
  return list
})()

// What a read shows, as CommentTree.Shown does: `levels` levels below the start, with every reply counted.
function shownComments(ordered, start, levels) {
  return ordered
    .map((comment, at) => {
      let replies = 0
      while (ordered[at + 1 + replies]?.depth > comment.depth) replies++
      return { ...comment, replies }
    })
    .filter((comment) => !levels || comment.depth <= start + levels)
}

// The threads in the order `sort` asks for, as CommentTree.Sorted does (E09-04, ADR-0058, ADR-0081): «popular» — the
// highest rated first, then the most replies, then the older; «date» — the newest first. Replies keep the order of the
// tree. The rating is the others' likes, a like weighing 1 (ReactionWeights): the order is the same for every client.
function sortedThreads(shown, sort) {
  const threads = []
  for (const comment of shown) {
    if (comment.depth === 1 || threads.length === 0) threads.push([])
    threads.at(-1).push(comment)
  }
  const byDate = (a, b) => a[0].createdAt.localeCompare(b[0].createdAt)
  const rating = (thread) => othersLikes.get(`comment:${thread[0].id}`) ?? 0
  threads.sort(
    sort === 'date'
      ? (a, b) => byDate(b, a)
      : (a, b) => rating(b) - rating(a) || b[0].replies - a[0].replies || byDate(a, b),
  )
  return threads.flat()
}

// The comments others write while a test's page is open (E09-09, ADR-0112): POST /__comment-arrival keeps one by
// `author` (anna or boris) under a post, and the test pushes its `comments.posted` event. Only its branch and its place
// read it, so the trees the other tests read stay as they are. Its author's mark of the black list follows the reader
// (Борис is blocked by default, see blackListOf).
const arrivedComments = new Map() // id -> comment
function commentArrival(input) {
  const parent = input.parentId ? findComment(input.parentId) : null
  const author = input.author === 'boris' ? blogs[1].owner : blogs[0].owner
  const comment = {
    ...commentPost(randomUUID(), input.postId, parent, 0, input.text ?? 'Новый комментарий', author),
    createdAt: new Date().toISOString(),
    editableUntil: new Date(Date.now() + editMinutes * 60_000).toISOString(),
  }
  arrivedComments.set(comment.id, comment)
  return comment
}

function findComment(id) {
  return comments.find((item) => item.id === id) ?? arrivedComments.get(id)
}

// Where a comment stands (E09-07, ADR-0107): GET /api/v1/comments/{id}/place, its level and its ancestors, root first.
function commentPlace(comment) {
  const ancestors = []
  for (let parent = comment; parent.parentId;) {
    parent = findComment(parent.parentId)
    ancestors.unshift(parent.id)
  }
  return { id: comment.id, postId: comment.postId, depth: comment.depth, ancestors }
}

// The comments of the authors the reader blocked come marked (E11-06, ADR-0091); a guest's read marks none.
function withBlocked(request, shown) {
  const blocked = blockedAuthors(request)
  if (blocked.size === 0) return shown
  return shown.map((comment) =>
    blocked.has(comment.authorAccountId) ? { ...comment, authorBlocked: true } : comment,
  )
}

// A moderator's sanctions of comments (E15-04b, ADR-0225): POST and DELETE
// /api/v1/moderation/comments/{id}/sanctions/{comment_deletion|comment_thread_hiding} and GET
// /api/v1/moderation/posts/{id}/comment-sanctions. A test makes its own client a moderator of the platform (POST
// /__comment-moderator?client=); the sanctions are kept per client address, so the trees of the other tests stay as they
// are. The real rules are the backend's (CommentSanctionApiTests).
// A guest comment erased on its author's request (E19-18, ADR-0256): POST
// /api/v1/moderation/comments/{id}/guest-erasure with a note, kept per client address as well; it cannot be given back.
const commentModerators = new Set() // client addresses
const commentSanctions = new Map() // client address -> sanctions, newest first
const erasedGuests = new Map() // client address -> erased comment ids

function withSanctions(request, ordered) {
  const held = commentSanctions.get(clientOf(request)) ?? []
  const erased = erasedGuests.get(clientOf(request)) ?? new Set()
  if (held.length === 0 && erased.size === 0) return ordered
  const on = (id, kind) =>
    held.some((item) => item.commentId === id && item.kind === kind) ||
    (kind === 'comment_deletion' && erased.has(id))
  const shown = []
  let hiddenBelow = Infinity
  for (const comment of ordered) {
    if (comment.depth > hiddenBelow) continue
    hiddenBelow = on(comment.id, 'comment_thread_hiding') ? comment.depth : Infinity
    if (hiddenBelow !== Infinity) continue
    shown.push(
      on(comment.id, 'comment_deletion')
        ? { ...comment, deleted: true, text: '', authorAccountId: null, guest: null, attachments: [] }
        : comment,
    )
  }
  // A stub nothing is shown under is not shown either.
  return shown.filter((comment, at) => !comment.deleted || shown[at + 1]?.depth > comment.depth)
}

async function commentSanctionRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const allowed = commentModerators.has(client)
  const held = commentSanctions.get(client) ?? []
  const [, postId] = url.pathname.match(/\/posts\/([^/]+)\/comment-sanctions$/) ?? []
  if (postId)
    return send(response, 200, {
      allowed,
      sanctions: allowed ? held.filter((item) => item.postId === postId) : [],
      erasesGuests: allowed,
    })
  if (!allowed) return send(response, 403, { status: 403, code: 'moderation.not_topic_staff' })
  const [, erasing] = url.pathname.match(/\/comments\/([^/]+)\/guest-erasure$/) ?? []
  if (erasing) {
    const comment = findComment(erasing)
    if (!comment) return send(response, 404, { status: 404, code: 'moderation.comment_not_found' })
    if (comment.kind !== 'guest')
      return send(response, 409, { status: 409, code: 'moderation.comment_not_guest' })
    const input = JSON.parse((await readBody(request)) || '{}')
    if (typeof input.note !== 'string' || input.note.trim() === '')
      return send(response, 400, invalid({ note: ['Напишите, откуда пришёл запрос и как узнали автора.'] }))
    erasedGuests.set(client, new Set([...(erasedGuests.get(client) ?? []), erasing]))
    return send(response, 204)
  }
  const [, id, kind] = url.pathname.match(/\/comments\/([^/]+)\/sanctions\/([a-z_]+)$/) ?? []
  const holding = held.find((item) => item.commentId === id && item.kind === kind)
  if (request.method === 'DELETE') {
    if (!holding) return send(response, 404, { status: 404, code: 'moderation.not_applied' })
    commentSanctions.set(
      client,
      held.filter((item) => item !== holding),
    )
    return send(response, 204)
  }
  const comment = findComment(id)
  if (!comment) return send(response, 404, { status: 404, code: 'moderation.comment_not_found' })
  if (holding) return send(response, 409, { status: 409, code: 'moderation.already_applied' })
  const input = JSON.parse((await readBody(request)) || '{}')
  const reason = sanctionReasons.find((item) => item.code === input.reason)
  if (!reason) return send(response, 400, invalid({ reason: ['Выберите причину из справочника.'] }))
  const sanction = {
    id: randomUUID(),
    commentId: id,
    postId: comment.postId,
    kind,
    reason: reason.code,
    reasonTitle: reason.title,
    note: input.note ?? null,
    appliedAt: new Date().toISOString(),
    authorAccountId: comment.authorAccountId ?? null,
    text: comment.text,
  }
  commentSanctions.set(client, [sanction, ...held])
  return send(response, 201, sanction)
}

// The personal blogs of the shown comments' authors, each once (#367, ADR-0054): the page asks for no profile per author.
function commentAuthors(request, shown) {
  const accounts = new Set(shown.filter((c) => !c.deleted && c.authorAccountId).map((c) => c.authorAccountId))
  return blogs
    .filter((blog) => blog.type === 'personal' && accounts.has(blog.owner))
    .map((blog) => edited(blog, request))
    .map((blog) => ({
      accountId: blog.owner,
      id: blog.id,
      name: blog.name ?? null,
      nickname: blog.nickname ?? null,
      avatarSources: blog.avatarSources ?? [],
      verified: false,
    }))
}

function commentTree(request, response, url) {
  const levels = Number(url.searchParams.get('levels')) || null
  const sort = url.searchParams.get('sort') ?? 'popular'
  const [, postId] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/comments$/) ?? []
  if (postId) {
    if (!['popular', 'date'].includes(sort))
      return send(response, 400, {
        status: 400,
        errors: { sort: ['Порядок комментариев — popular или date.'] },
      })
    if (!posts.some((item) => item.id === postId) && !written.has(postId))
      return send(response, 404, { status: 404, code: 'comments.post_not_found' })
    const ordered = withSanctions(
      request,
      comments.filter((comment) => comment.postId === postId),
    )
    const shown = withCommentPin(request, sortedThreads(shownComments(ordered, 0, levels), sort), postId)
    const closed = commentsClosed(written.get(postId), subject(request))
    return send(response, 200, {
      postId,
      maxDepth: 8,
      comments: withBlocked(request, shown),
      closed,
      authors: commentAuthors(request, shown),
    })
  }
  const [, id, read] = url.pathname.match(/^\/api\/v1\/comments\/([^/]+)\/(branch|place)$/) ?? []
  const arrival = arrivedComments.get(id)
  if (arrival) {
    if (read === 'place') return send(response, 200, commentPlace(arrival))
    const blocked =
      subject(request) !== null &&
      blackListOf(request).some((entry) => entry.accountId === arrival.authorAccountId)
    return send(response, 200, {
      postId: arrival.postId,
      maxDepth: 8,
      comments: [{ ...arrival, replies: 0, authorBlocked: blocked }],
      authors: commentAuthors(request, [arrival]),
    })
  }
  const at = comments.findIndex((comment) => comment.id === id)
  if (at < 0) return send(response, 404, { status: 404, code: 'comments.comment_not_found' })
  const root = comments[at]
  if (read === 'place') return send(response, 200, commentPlace(root))
  let end = at + 1
  while (comments[end]?.depth > root.depth) end++
  const branch = shownComments(withSanctions(request, comments.slice(at, end)), root.depth, levels)
  return send(response, 200, {
    postId: root.postId,
    maxDepth: 8,
    comments: withBlocked(request, branch),
    authors: commentAuthors(request, branch),
  })
}

// Writing a comment (E09-03): POST /api/v1/posts/{postId}/comments with the checks of the server (a signed-in account,
// a text, a parent under the post that takes replies). The comment is answered, not kept: tests run in parallel against
// one fake, and the trees the other tests read stay as they are. A text «сбой» fails as the server would. Борис has
// blocked the fake provider's account (E11-06, ADR-0091): a comment under his post «Книги осени» is refused with
// `403 comments.blocked`.
async function writeComment(request, response, postId) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const post =
    posts.find((item) => item.id === postId) ??
    (written.get(postId)?.status === 'published' ? written.get(postId) : undefined)
  if (!post) return send(response, 404, { status: 404, code: 'comments.post_not_found' })
  const closed = commentsClosed(written.get(postId), account)
  if (closed)
    return send(response, 403, {
      status: 403,
      code: 'comments.closed',
      detail:
        closed === 'nobody'
          ? 'Автор закрыл комментарии к посту.'
          : 'Комментировать пост могут только подписчики автора.',
    })
  if (post.authorAccountId === blogs[1].owner && account !== blogs[1].owner)
    return send(response, 403, {
      status: 403,
      code: 'comments.blocked',
      detail: 'Автор заблокировал вас: отвечать ему нельзя.',
    })
  const input = JSON.parse((await readBody(request)) || '{}')
  const text = typeof input.text === 'string' ? commentMentionText(input.text.trim()) : ''
  if (text === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  const parent = input.parentId ? comments.find((comment) => comment.id === input.parentId) : null
  const errors = {}
  // The attachments (E09-10, ADR-0139): the files this client uploaded, up to four pictures or one video.
  const attached = Array.isArray(input.attachments) ? input.attachments : []
  const files = attached.map((item) => uploads.find((file) => file.id === item?.media))
  const videoCount = files.filter((file) => file && videos.has(file.id)).length
  if (files.some((file) => !file))
    errors['attachments[0].media'] = ['Такого изображения или видео нет среди ваших загрузок.']
  else if (files.length > 4 || videoCount > 1 || (videoCount > 0 && files.length > 1))
    errors.attachments = ['К комментарию — до 4 изображений или одно видео.']
  if (!text && attached.length === 0) errors.text = ['Напишите текст комментария.']
  if (input.parentId && (!parent || parent.postId !== postId))
    errors.parentId = ['Под этим постом нет такого комментария.']
  else if (parent?.kind === 'guest') errors.parentId = ['На гостевой комментарий ответить нельзя.']
  if (Object.keys(errors).length > 0) return send(response, 400, { status: 400, code: 'validation', errors })
  const attachments = attached.map((item, i) =>
    videos.has(files[i].id)
      ? { media: item.media, kind: 'video', width: null, height: null, sources: [], preview: null }
      : {
          media: item.media,
          kind: 'image',
          width: item.width ?? 1,
          height: item.height ?? 1,
          sources: [320, 640, 1280, 1920].map((width) => ({
            url: `http://127.0.0.1:${port}/__images/${item.media}-${width}.webp`,
            width,
          })),
          preview: null,
        },
  )
  const comment = {
    id: randomUUID(),
    postId,
    parentId: parent?.id ?? null,
    depth: (parent?.depth ?? 0) + 1,
    kind: 'native',
    authorAccountId: account,
    guest: null,
    text,
    createdAt: new Date().toISOString(),
    editedAt: null,
    editableUntil: new Date(Date.now() + editMinutes * 60_000).toISOString(),
    deleted: false,
    authorBlocked: false,
    attachments,
    mentions: commentMentionsOf(text),
    replies: 0,
    underReview: text.includes('bit.ly'),
  }
  keepJourneyComment(post, comment, parent)
  return send(response, 201, comment)
}

// The key scenarios end to end (E17-07, e2e/journeys.spec.ts): a comment under a post written by a test with its own
// client address is kept, so the author sees it after a reload, and another account's comment puts «прокомментировал
// ваш пост» on top of the author's notifications at that address and tells its tabs, as the workers host would. The
// seeded posts and the posts of tests without an address keep the old way: a comment is answered, not kept.
function keepJourneyComment(post, comment, parent) {
  if (!post.client || !written.has(post.id)) return
  const kept = { ...comment, replies: 0 }
  if (parent) {
    let at = comments.indexOf(parent) + 1
    while (comments[at]?.depth > parent.depth) at++
    comments.splice(at, 0, kept)
  } else comments.push(kept)
  if (comment.authorAccountId === post.authorAccountId) return
  const actor = blogs.find((blog) => blog.type === 'personal' && blog.owner === comment.authorAccountId)
  const list = notificationsAt(post.client)
  list.unshift({
    ...list[0],
    id: randomUUID(),
    type: 'post_comment',
    actor: actor
      ? {
          accountId: actor.owner,
          blogId: actor.id,
          name: actor.name,
          nickname: actor.nickname,
          avatarSources: [],
        }
      : list[0].actor,
    postId: post.id,
    commentId: comment.id,
    reactionKind: null,
    createdAt: comment.createdAt,
    read: false,
    group: randomUUID(),
    actorCount: 1,
    threadMuted: false,
  })
  tellNotificationsChanged(post.client)
}

// The own comments, changing and deleting them (E09-05, ADR-0059): GET /api/v1/posts/{postId}/comments/mine lists the
// signed-in account's comments under the post; PATCH and DELETE /api/v1/comments/{id} check the author and the time to
// change the text, as the server does. Like a comment written, a change is answered, not kept. A comment the fake does
// not know is one the test has just written (it was not kept either): it is the caller's, still in its time. A text
// «сбой» fails as the server would.
// The opening of a post's comments (E09-08, ADR-0109): POST /api/v1/posts/{postId}/comments/visit. Kept per client
// address and post: the first opening has nothing new, every later one names the comments of `freshTexts` under the
// post, in the order of the tree. A request with no client address (most tests) always opens for the first time, so no
// other test meets the marks. Which comments are new by the real rules is tested by the backend
// (CommentVisitApiTests).
const freshTexts = new Set([
  'Седьмой уровень',
  'Ещё ответ во второй ветке',
  'Комментарий из обсуждения канала',
])
const commentVisits = new Map() // `${client} ${postId}` -> the previous opening
function visitComments(request, response, postId) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (!posts.some((item) => item.id === postId))
    return send(response, 404, { status: 404, code: 'comments.post_not_found' })
  const client = clientOf(request)
  const key = `${client} ${postId}`
  const previousVisitAt = client ? (commentVisits.get(key) ?? null) : null
  if (client) commentVisits.set(key, new Date().toISOString())
  const newIds = previousVisitAt
    ? comments.filter((c) => c.postId === postId && freshTexts.has(c.text)).map((c) => c.id)
    : []
  return send(response, 200, { postId, previousVisitAt, newIds })
}

function ownComments(request, response, postId) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const post = posts.find((item) => item.id === postId) ?? written.get(postId)
  if (post?.status !== 'published')
    return send(response, 404, { status: 404, code: 'comments.post_not_found' })
  const ids = comments.filter((c) => c.postId === postId && c.authorAccountId === account).map((c) => c.id)
  const closed = commentsClosed(written.get(postId), account)
  const held = (holds.get(clientOf(request))?.comments ?? []).filter((c) => c.postId === postId)
  return send(response, 200, { postId, ids, closed, postAuthor: post.authorAccountId === account, held })
}

// The pinned comment (E09-12, ADR-0167): PUT and DELETE /api/v1/comments/{id}/pin by the post's author, of a comment
// under the post itself, with the API's refusals. The pins are kept per client address (`x-forwarded-for`), as the
// posts' pins are, so parallel tests never see each other's: the tree puts the pinned thread first, marked `pinned`.
const commentPins = new Map() // client address -> Map(post id -> comment id)

function withCommentPin(request, shown, postId) {
  const pinned = commentPins.get(clientOf(request))?.get(postId)
  const marked = shown.map((comment) => ({ ...comment, pinned: comment.id === pinned }))
  const at = marked.findIndex((comment) => comment.pinned && comment.depth === 1)
  if (at < 0) return marked
  let end = at + 1
  while (end < marked.length && marked[end].depth > 1) end++
  return [...marked.slice(at, end), ...marked.slice(0, at), ...marked.slice(end)]
}

// Deleting a thread (E09-13, ADR-0184): DELETE /api/v1/comments/{id}/thread by the post's author, with the API's
// refusals. Like an own comment deleted, the deletion is answered, not kept: the page drops the thread itself, and the
// journal and the notifications are tested by the backend (CommentThreadApiTests, CommentThreadDeletedWorkersTests).
function deleteCommentThread(request, response, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const comment = findComment(id)
  const post = comment && (posts.find((item) => item.id === comment.postId) ?? written.get(comment.postId))
  if (!comment || post?.status !== 'published')
    return send(response, 404, { status: 404, code: 'comments.comment_not_found' })
  if (post.authorAccountId !== account)
    return send(response, 403, { status: 403, code: 'comments.not_post_author' })
  return send(response, 204)
}

function pinComment(request, response, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const comment = findComment(id)
  const post = comment && (posts.find((item) => item.id === comment.postId) ?? written.get(comment.postId))
  if (!comment || post?.status !== 'published')
    return send(response, 404, { status: 404, code: 'comments.comment_not_found' })
  if (post.authorAccountId !== account)
    return send(response, 403, { status: 403, code: 'comments.not_post_author' })
  const client = clientOf(request)
  const own = commentPins.get(client) ?? new Map()
  if (request.method === 'DELETE') {
    if (own.get(comment.postId) === id) own.delete(comment.postId)
  } else {
    if (comment.depth !== 1) return send(response, 409, { status: 409, code: 'comments.pin_not_top_level' })
    own.set(comment.postId, id)
  }
  commentPins.set(client, own)
  return send(response, 204)
}

async function changeComment(request, response, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const known = comments.find((comment) => comment.id === id)
  if (known && known.authorAccountId !== account)
    return send(response, 403, { status: 403, code: 'comments.not_author' })
  if (request.method === 'DELETE') return send(response, 204)
  if (known) return send(response, 403, { status: 403, code: 'comments.edit_closed' })
  const input = JSON.parse((await readBody(request)) || '{}')
  const text = typeof input.text === 'string' ? commentMentionText(input.text.trim()) : ''
  if (text === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  if (!text)
    return send(response, 400, {
      status: 400,
      code: 'validation',
      errors: { text: ['Напишите текст комментария.'] },
    })
  const now = new Date()
  return send(response, 200, {
    id,
    postId: '',
    parentId: null,
    depth: 1,
    kind: 'native',
    authorAccountId: account,
    guest: null,
    text,
    createdAt: now.toISOString(),
    editedAt: now.toISOString(),
    editableUntil: new Date(now.getTime() + editMinutes * 60_000).toISOString(),
    deleted: false,
    authorBlocked: false,
    attachments: [],
    mentions: commentMentionsOf(text),
    replies: 0,
  })
}

// Mentions in comments (E09-11, ADR-0165): as the server does, a mention keeps the blog's id alone and the comment's
// view names the blogs it mentions as they are now. GET /api/v1/posts/{postId}/participants?q=&limit= gives the post's
// author and then the latest commenters, without the person asking, whose name has a word or whose nickname begins so.
const commentMention = /<a data-mention="([0-9a-fA-F-]{36})">[^<]*<\/a>/g
const commentMentionText = (text) =>
  text.replace(commentMention, (_, id) => `<a data-mention="${id.toLowerCase()}"></a>`)
const commentMentionsOf = (text) =>
  Object.fromEntries(
    [...text.matchAll(/<a data-mention="([0-9a-f-]{36})"><\/a>/g)]
      .map((m) => blogs.find((blog) => blog.id === m[1]))
      .filter(Boolean)
      .map((blog) => [blog.id, { id: blog.id, name: blog.name, nickname: blog.nickname }]),
  )
function postParticipants(request, response, url, postId) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const post = posts.find((item) => item.id === postId) ?? written.get(postId)
  if (!post) return send(response, 404, { status: 404, code: 'comments.post_not_found' })
  const q = (url.searchParams.get('q') ?? '').trim().replace(/^@/, '').toLowerCase()
  const limit = Number(url.searchParams.get('limit') ?? 8)
  const authors = comments
    .filter((comment) => comment.postId === postId && comment.kind === 'native' && !comment.deleted)
    .sort((a, b) => b.createdAt.localeCompare(a.createdAt))
    .map((comment) => comment.authorAccountId)
  const people = [...new Set([post.authorAccountId, ...authors])].filter((id) => id && id !== account)
  const found = people
    .map((id) => blogs.find((blog) => blog.type === 'personal' && blog.owner === id))
    .filter(Boolean)
    .filter(
      (blog) =>
        !q ||
        (blog.nickname ?? '').toLowerCase().startsWith(q) ||
        (blog.name ?? '')
          .toLowerCase()
          .split(/\s+/)
          .some((word) => word.startsWith(q)),
    )
    .slice(0, limit)
    .map((blog) => ({ blogId: blog.id, name: blog.name, nickname: blog.nickname }))
  return send(response, 200, found)
}

// Publishing (E05-09, ADR-0046): GET /api/v1/topics, POST /api/v1/posts (a draft), PUT /api/v1/posts/{id} and
// POST /api/v1/posts/{id}/publish with the checks of PostChecks: a post with no text is refused, as is a title longer
// than 120 characters. A post whose text is «сбой» fails as an unavailable API would. Written posts stay out of the
// feed (tests run in parallel against this one fake), are found by GET /api/v1/posts/{id} and have no slug.
const written = new Map() // id -> post
written.set(arabicPost.id, arabicPost)
// A post carried over from a Telegram channel (E19-12, FR-TG-5, ADR-0244): the mark «из Telegram» leads to the original.
// Out of the feed, found by its id.
const telegramPostId = '0195f3a0-0000-7000-8000-0000000000e8'
written.set(telegramPostId, {
  ...arabicPost,
  id: telegramPostId,
  title: 'Заметка из канала',
  body: {
    version: 1,
    blocks: [{ id: 't1', type: 'paragraph', data: { text: 'Пост, перенесённый из канала.' } }],
  },
  origin: 'telegram',
  source: { channel: '-1001', message: '42', url: 'https://t.me/zapiski/42' },
})
// A long read with a table of contents (E07-15, ADR-0154): three H2 and one H3, paragraphs enough to scroll between
// them, and the reading time the server would count. Out of the feed, found by its id.
const longReadId = '0195f3a0-0000-7000-8000-0000000000e9'
written.set(longReadId, {
  ...arabicPost,
  id: longReadId,
  title: 'Большой разбор',
  readingMinutes: 6,
  body: {
    version: 1,
    blocks: ['Введение', 'Подробности', 'Примеры', 'Итоги'].flatMap((text, i) => [
      { id: `lh${i}`, type: 'header', data: { text, level: i === 2 ? 3 : 2 } },
      ...Array.from({ length: 6 }, (_, j) => ({
        id: `lp${i}-${j}`,
        type: 'paragraph',
        data: { text: 'Абзац длинного текста, чтобы было что листать. '.repeat(12) },
      })),
    ]),
  },
})
// A long read with an automatic summary (E17-11, ADR-0271). Out of the feed, found by its id.
const summaryPostId = '0195f3a0-0000-7000-8000-0000000000ea'
written.set(summaryPostId, {
  ...arabicPost,
  id: summaryPostId,
  title: 'Как мы строили теплицу',
  readingMinutes: 5,
  body: {
    version: 1,
    blocks: Array.from({ length: 8 }, (_, i) => ({
      id: `sp${i}`,
      type: 'paragraph',
      data: { text: 'Каркас, плёнка, полив и всё, что пошло не так за первый сезон. '.repeat(6) },
    })),
  },
})
const titleMaxLength = 120
const hasText = (body) =>
  (body?.blocks ?? []).some(
    (block) =>
      block?.type === 'image' ||
      block?.type === 'gallery' ||
      block?.type === 'video' ||
      block?.type === 'audio' ||
      block?.type === 'file' ||
      block?.type === 'embed' ||
      block?.type === 'link' ||
      String(block?.data?.text ?? block?.data?.code ?? '')
        .replace(/<[^>]*>|&nbsp;/g, '')
        .trim(),
  )
// Mentions (E05-21, ADR-0148): as the server does, a mention in a text field keeps the blog's id alone, and the
// post's view names the blogs it mentions as they are now (PostView.mentions); a blog the fake does not know is gone.
const storedMention = /<a\b[^>]*\bdata-mention="([0-9a-f-]{36})"[^>]*>.*?<\/a>/giu
const textFieldsOf = (block) => [block?.data?.text, block?.data?.caption, ...(block?.data?.items ?? [])]
function stripMentions(body) {
  for (const block of body?.blocks ?? []) {
    if (!block?.data) continue
    for (const field of ['text', 'caption'])
      if (typeof block.data[field] === 'string')
        block.data[field] = block.data[field].replace(storedMention, '<a data-mention="$1"></a>')
    if (Array.isArray(block.data.items))
      block.data.items = block.data.items.map((item) =>
        typeof item === 'string' ? item.replace(storedMention, '<a data-mention="$1"></a>') : item,
      )
  }
  return body
}
const mentionsOf = (body) =>
  Object.fromEntries(
    (body?.blocks ?? [])
      .flatMap(textFieldsOf)
      .filter((text) => typeof text === 'string')
      .flatMap((text) => [...text.matchAll(/data-mention="([0-9a-f-]{36})"/g)].map((m) => m[1]))
      .map((id) => blogs.find((blog) => blog.id === id))
      .filter(Boolean)
      .map((blog) => [blog.id, { id: blog.id, name: blog.name, nickname: blog.nickname }]),
  )

// The tags the editor's suggestion offers after `#` (E05-21, ADR-0148): GET /api/v1/tags/suggestions?q= by their
// beginning, the most used first; the prefix `сбой` fails as an unavailable API would.
const knownTags = [
  { name: 'кино', posts: 12 },
  { name: 'кинотеатр', posts: 3 },
  { name: 'видео', posts: 4 },
]
function tagSuggestions(response, url) {
  const prefix = (url.searchParams.get('q') ?? '').trim().replace(/^#/, '').toLowerCase()
  if (!/^[\p{L}\p{M}\p{N}_]{1,64}$/u.test(prefix))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { q: ['invalid'] } })
  if (prefix === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  return send(
    response,
    200,
    knownTags.filter((tag) => tag.name.startsWith(prefix)),
  )
}

// The sources of the pictures of image and gallery blocks (E05-06, E05-12, PostView.images), link cards and person
// photos (E05-19): the widths of
// PostImages.Variants.
const imagesOf = (body) =>
  Object.fromEntries(
    (body?.blocks ?? [])
      .flatMap((block) =>
        block?.type === 'image'
          ? [block.data?.media]
          : block?.type === 'gallery'
            ? (block.data?.items ?? []).map((item) => item?.media)
            : block?.type === 'link'
              ? [block.data?.image]
              : block?.type === 'person'
                ? [block.data?.photo]
                : [],
      )
      .filter(Boolean)
      .map((media) => [
        media,
        [320, 640, 960, 1280, 1920].map((width) => ({
          url: `http://127.0.0.1:${port}/__images/${media}-${width}.webp`,
          width,
        })),
      ]),
  )

// The own cover of a post (E05-24, ADR-0150), as PostImages.CoversAsync gives it: the card's sources cut to 1.91 : 1
// and the absolute link of the 1200 by 630 JPEG for og:image; a file this client did not upload is no cover.
const coverOf = (media) =>
  media
    ? {
        media,
        sources: [640, 960, 1280, 1920].map((width) => ({
          url: `http://127.0.0.1:${port}/__images/${media}-cover-${width}.webp`,
          width,
        })),
        preview: null,
        openGraphImage: `http://127.0.0.1:${port}/__images/${media}-og.jpg`,
      }
    : null

// The picture of a link to a post (E17-01, ADR-0207): the cover, or else the first picture of the body.
const openGraphImageOf = (found) => {
  const [first] = Object.keys(imagesOf(found.body))
  return found.cover?.openGraphImage ?? coverOf(first)?.openGraphImage ?? null
}

// Who may comment under a written post (E05-24, ADR-0150): the author always; `nobody` closes it to everyone else and
// `subscribers` to everyone else here (the fake keeps no subscriptions of the account that reads).
const commentsClosed = (post, account) =>
  !post || post.authorAccountId === account || !['nobody', 'subscribers'].includes(post.comments)
    ? null
    : post.comments

// A post of pictures for the full-screen viewer (E06-05, ADR-0134): a photo with a caption and a gallery of three. Like
// the Arabic post it is one of the `written` posts (found by its id, no slug), out of the seeded feeds.
const picturesBody = {
  version: 1,
  blocks: [
    { id: 'v1', type: 'paragraph', data: { text: 'Пост с фотографиями.' } },
    {
      id: 'v2',
      type: 'image',
      data: { media: 'viewer-photo', width: 1600, height: 900, caption: 'Одно фото' },
    },
    {
      id: 'v3',
      type: 'gallery',
      data: {
        items: [
          { media: 'viewer-g1', width: 1200, height: 800 },
          { media: 'viewer-g2', width: 800, height: 1200 },
          { media: 'viewer-g3', width: 1000, height: 1000 },
        ],
        caption: 'Три фото',
      },
    },
  ],
}
written.set('0195f3a0-0000-7000-8000-0000000000ca', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000ca',
  title: 'Фотографии',
  body: picturesBody,
  images: imagesOf(picturesBody),
})
// A post with an animated GIF whose looping video is ready (E06-08, ADR-0164, e2e/gif-loop.spec.ts): the page plays
// it muted in a loop over the picture. Its files are stand-in bytes: Chromium of the tests plays no H.264 anyway.
const loopBody = {
  version: 1,
  blocks: [
    { id: 'l1', type: 'paragraph', data: { text: 'Пост с гифкой.' } },
    { id: 'l2', type: 'image', data: { media: 'loop-gif', width: 480, height: 270, caption: '' } },
  ],
}
written.set('0195f3a0-0000-7000-8000-0000000001a4', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000001a4',
  title: 'Гифка',
  body: loopBody,
  images: imagesOf(loopBody),
  imageLoops: {
    'loop-gif': {
      mp4Url: '/api/v1/media/loop-gif/loop/loop.mp4',
      webmUrl: '/api/v1/media/loop-gif/loop/loop.webm',
    },
  },
})
// A post with a code block far below the first screen (E05-15, ADR-0145, e2e/code.spec.ts): its highlighter loads
// only once the reader scrolls to it.
written.set('0195f3a0-0000-7000-8000-0000000000cb', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000cb',
  title: 'Код внизу',
  body: {
    version: 1,
    blocks: [
      ...Array.from({ length: 40 }, (_, index) => ({
        id: `p${index}`,
        type: 'paragraph',
        data: { text: `Абзац ${index + 1} перед кодом, чтобы код оказался ниже первого экрана.` },
      })),
      {
        id: 'code1',
        type: 'code',
        data: { code: 'function add(a, b) {\n\treturn a + b // сумма\n}', language: 'javascript' },
      },
    ],
  },
  images: {},
})

// A post with a formula that parses and one that does not (E05-26, ADR-0151, e2e/formula.spec.ts): the site's server
// draws the first to MathML and shows the second as its source.
written.set('0195f3a0-0000-7000-8000-0000000000ce', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000ce',
  title: 'Формулы',
  body: {
    version: 1,
    blocks: [
      { id: 'f1', type: 'formula', data: { latex: 'e^{i\\pi} + 1 = 0' } },
      { id: 'f2', type: 'formula', data: { latex: '\\frac{1}{<b>2</b>' } },
    ],
  },
  images: {},
})

// A post with formulas in the lines of its text (E05-26b, ADR-0151, e2e/inline-formula.spec.ts): one drawn, a wide one
// that scrolls in its line, one whose source is broken.
written.set('0195f3a0-0000-7000-8000-0000000000dc', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000dc',
  title: 'Формулы в тексте',
  body: {
    version: 1,
    blocks: [
      {
        id: 'p1',
        type: 'paragraph',
        data: {
          text: 'Энергия покоя <span data-formula="">E = mc^2</span> известна каждому, а корень <span data-formula="">\\sqrt{\\frac{a}{b}}</span> стоит в той же строке.',
        },
      },
      {
        id: 'p2',
        type: 'paragraph',
        data: {
          text: `Длинная сумма <span data-formula="">${Array.from({ length: 45 }, (_, i) => `x_{${i}}`).join(' + ')}</span> и хвост.`,
        },
      },
      {
        id: 'p3',
        type: 'paragraph',
        data: { text: 'Сломана: <span data-formula="">\\frac{1}{&lt;b&gt;2&lt;/b&gt;</span>.' },
      },
    ],
  },
  images: {},
})

// A post with a wide table (E05-28, ADR-0153, e2e/table.spec.ts): twelve columns of long headings, wider than the
// content column in both profiles, so the table scrolls inside its block and never the page.
written.set('0195f3a0-0000-7000-8000-0000000000cf', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000cf',
  title: 'Таблица',
  body: {
    version: 1,
    blocks: [
      {
        id: 't1',
        type: 'table',
        data: {
          withHeadings: true,
          content: [
            Array.from({ length: 12 }, (_, i) => `Показатель номер ${i + 1}`),
            Array.from({ length: 12 }, (_, i) => `<b>${(i + 1) * 100}</b> единиц`),
          ],
        },
      },
    ],
  },
  images: {},
})

// A post with person cards and big numbers (E05-19, ADR-0159, e2e/person-number.spec.ts): a long name and a long
// caption without spaces, and a long value, that must wrap inside the content column on a phone; one card has no photo.
written.set('0195f3a0-0000-7000-8000-0000000000d0', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000d0',
  title: 'Персоны и числа',
  body: {
    version: 1,
    blocks: [
      {
        id: 'p1',
        type: 'person',
        data: {
          photo: '',
          name: 'Константинопольская-Длиннофамильная Анна-Мария',
          caption: 'Главный <b>редактор</b> и автор-составитель-иллюстратор-переводчик сборника',
        },
      },
      { id: 'n1', type: 'number', data: { value: '1 000 000 000 000 ₽', caption: 'оборот <i>за год</i>' } },
      { id: 'n2', type: 'number', data: { value: '42 %', caption: '' } },
    ],
  },
  images: {},
})

// A post embedding another one and a deleted one (E05-20, ADR-0160, e2e/embedded-post.spec.ts).
written.set('0195f3a0-0000-7000-8000-0000000000d1', {
  ...arabicPost,
  id: '0195f3a0-0000-7000-8000-0000000000d1',
  title: 'Встроенные посты',
  body: {
    version: 1,
    blocks: [
      { id: 'p1', type: 'paragraph', data: { text: 'Читайте также:' } },
      { id: 'e1', type: 'embeddedPost', data: { post: '0195f3a0-0000-7000-8000-0000000000d0' } },
      { id: 'e2', type: 'embeddedPost', data: { post: '0195f3a0-0000-7000-8000-0000000000ef' } },
    ],
  },
  images: {},
})

// «Читайте также» (E07-12, ADR-0211, e2e/recommendations.spec.ts): GET /api/v1/posts/{id}/recommendations of one post
// gives the first six of seven posts the client has not opened; any other post has nothing to recommend, so the block
// is not on the pages of the other tests.
const recommendingId = '0195f3a0-0000-7000-8000-0000000002c0'
const recommendedIds = [1, 2, 3, 4, 5, 6, 7].map((n) => `0195f3a0-0000-7000-8000-0000000002c${n}`)
;[recommendingId, ...recommendedIds].forEach((id, n) =>
  written.set(id, {
    ...arabicPost,
    id,
    // Another author's than the signed-in person's: one's own post is never recommended, nor its opening counted.
    blogId: blogs[1].id,
    authorAccountId: blogs[1].owner,
    title: n === 0 ? 'Зимнее чтение' : `Рекомендация ${n}`,
    body: {
      version: 1,
      blocks: [{ id: 'p1', type: 'paragraph', data: { text: 'Книга на длинный вечер. '.repeat(n + 1) } }],
    },
    images: {},
  }),
)

function recommendationsRoute(request, response, postId) {
  const post = posts.find((item) => item.id === postId) ?? written.get(postId)
  if (!post || post.status !== 'published')
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const opened = subject(request) ? viewedHistory.get(clientOf(request)) : null
  const ids = postId === recommendingId ? recommendedIds.filter((id) => !opened?.has(id)) : []
  return send(response, 200, { items: ids.slice(0, 6).map(cardOf) })
}

// The recommended posts of the section «Рейтинг» (E14-06, ADR-0221, e2e/recommended-posts.spec.ts): GET
// /api/v1/recommendations gives the seven posts above and one of «Книги», without those the client opened; to a subscriber of
// «Книги» that one comes first and the list is personal.
const bookOfTheWeekId = '0195f3a0-0000-7000-8000-0000000002c8'
written.set(bookOfTheWeekId, {
  ...written.get(recommendedIds[0]),
  id: bookOfTheWeekId,
  blogId: blogs.find((blog) => blog.nickname === 'books').id,
  title: 'Книга недели',
})

function recommendedPostsRoute(request, response) {
  const reader = subject(request)
  const opened = reader ? viewedHistory.get(clientOf(request)) : null
  const followed = reader ? subscribedBy(request) : new Set()
  const personal = followed.has(written.get(bookOfTheWeekId).blogId)
  const ids = personal ? [bookOfTheWeekId, ...recommendedIds] : [...recommendedIds, bookOfTheWeekId]
  const items = ids
    .filter((id) => !opened?.has(id))
    .map((id) => ({ post: cardOf(id), subscribed: followed.has(written.get(id).blogId) }))
  return send(response, 200, { items, personal })
}

// Polls (E05-16, ADR-0146, e2e/poll.spec.ts): saving a post gives its poll blocks the server's ids — a poll keeps its id
// only when the author's earlier save gave it — and GET/PUT/DELETE /api/v1/polls/{id}[/vote] keep one vote per account.
// Tests run in parallel against this one fake, so the votes are kept per client (x-forwarded-for): each test counts
// only its own. The counts come to a voter and to the author.
const polls = new Map() // poll id -> { author, postId, anonymous, multiple, options: [id], votes: Map(client -> Map(account -> [option])) }

function fillPolls(body, account, postId) {
  for (const block of body?.blocks ?? []) {
    if (block?.type !== 'poll' || !block.data) continue
    const known = polls.get(block.data.poll)
    const poll =
      known && known.author === account && known.postId === postId
        ? known
        : { author: account, postId, votes: new Map(), options: [] }
    const id = poll === known ? block.data.poll : randomUUID()
    const options = (block.data.options ?? []).map((option) => ({
      id: poll.options.includes(option.id) ? option.id : randomUUID(),
      text: option.text,
    }))
    Object.assign(poll, {
      anonymous: block.data.anonymous === true,
      multiple: block.data.multiple === true,
      options: options.map((option) => option.id),
    })
    polls.set(id, poll)
    block.data = { ...block.data, poll: id, options }
  }
}

const pollPostId = '0195f3a0-0000-7000-8000-0000000000cc'
const pollId = '0195f3a0-0000-7000-8000-0000000000d1'
polls.set(pollId, {
  author: blogs[1].owner,
  postId: pollPostId,
  anonymous: false,
  multiple: false,
  options: ['0195f3a0-0000-7000-8000-0000000000d2', '0195f3a0-0000-7000-8000-0000000000d3'],
  votes: new Map(),
})
written.set(pollPostId, {
  ...arabicPost,
  id: pollPostId,
  blogId: blogs[1].id,
  authorAccountId: blogs[1].owner,
  title: 'Опрос Бориса',
  body: {
    version: 1,
    blocks: [
      {
        id: 'poll1',
        type: 'poll',
        data: {
          poll: pollId,
          question: 'Чай или кофе?',
          options: [
            { id: '0195f3a0-0000-7000-8000-0000000000d2', text: 'Чай' },
            { id: '0195f3a0-0000-7000-8000-0000000000d3', text: 'Кофе' },
          ],
          anonymous: false,
          multiple: false,
        },
      },
    ],
  },
  images: {},
})

function pollView(id, poll, account, client) {
  const votes = poll.votes.get(client) ?? new Map()
  const mine = account ? (votes.get(account) ?? []) : []
  const voters = votes.size
  const counts = poll.options.map((option) => [...votes.values()].filter((v) => v.includes(option)).length)
  const results =
    account && (mine.length > 0 || account === poll.author)
      ? {
          voters,
          options: poll.options.map((option, index) => ({
            id: option,
            votes: counts[index],
            percent: voters === 0 ? 0 : Math.round((counts[index] * 100) / voters),
          })),
        }
      : null
  return { id, anonymous: poll.anonymous, multiple: poll.multiple, mine, results }
}

async function pollRequest(request, response, id, vote) {
  const poll = polls.get(id)
  if (!poll || written.get(poll.postId)?.status !== 'published')
    return send(response, 404, { status: 404, code: 'polls.not_found' })
  const account = subject(request)
  const client = clientOf(request)
  if (!vote) return send(response, 200, pollView(id, poll, account, client))
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (!poll.votes.has(client)) poll.votes.set(client, new Map())
  const votes = poll.votes.get(client)
  if (request.method === 'DELETE') {
    votes.delete(account)
    return send(response, 200, pollView(id, poll, account, client))
  }
  const input = JSON.parse((await readBody(request)) || '{}')
  const options = Array.isArray(input.options) ? input.options : []
  if (
    options.length === 0 ||
    (!poll.multiple && options.length > 1) ||
    options.some((option) => !poll.options.includes(option))
  )
    return send(response, 400, { status: 400, code: 'validation', detail: 'Pick an option of this poll.' })
  votes.set(
    account,
    poll.options.filter((option) => options.includes(option)),
  )
  return send(response, 200, pollView(id, poll, account, client))
}

async function writePost(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id, action] = url.pathname.match(/^\/api\/v1\/posts(?:\/([^/]+))?(?:\/(publish))?$/) ?? []
  const existing = id ? written.get(id) : undefined
  // The co-author edits the title and the text of the published post (E07-13, ADR-0232); the rest stays the author's.
  const byCoAuthor = !action && existing?.status === 'published' && existing.coAuthorAccountId === account
  if (id && (!existing || (existing.authorAccountId !== account && !byCoAuthor)))
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })

  if (action === 'publish') {
    const errors = {}
    if ((existing.title ?? '').length > titleMaxLength)
      errors.title = [`Заголовок длиннее ${titleMaxLength} символов.`]
    if (!hasText(existing.body)) errors.body = ['Пустой пост опубликовать нельзя.']
    if (Object.keys(errors).length > 0)
      return send(response, 400, { status: 400, code: 'validation', errors })
    if (existing.status !== 'published') {
      const first = !existing.publishedAt
      Object.assign(existing, {
        status: 'published',
        // Publishing again a post taken off keeps its first date (E07-08, ADR-0155).
        publishedAt: existing.publishedAt ?? new Date().toISOString(),
        revision: (existing.revision ?? 1) + 1,
      })
      // What readers are shown from now on is a version (E07-09, ADR-0156).
      recordVersion(existing, first ? 'published' : 'republished')
    }
    dropTelegramProposal(existing.id)
    return send(response, 200, existing)
  }

  const input = JSON.parse((await readBody(request)) || '{}')
  if ((input.body?.blocks ?? []).some((block) => block?.data?.text === 'сбой'))
    return send(response, 500, { status: 500, code: 'internal' })
  // Drafts with autosave (E05-22, ADR-0131): an edit made from an older revision is refused, nothing is overwritten.
  if (existing && input.expectedRevision != null && input.expectedRevision !== (existing.revision ?? 1))
    return send(response, 409, { status: 409, code: 'posts.revision_conflict' })
  const own = blogs.find((blog) => blog.owner === account)
  const now = new Date().toISOString()
  fillLinkCards(input.body, account)
  const postId = existing?.id ?? randomUUID()
  fillPolls(input.body, account, postId)
  const fields = {
    blogId: input.blogId ?? existing?.blogId ?? own?.id ?? blogs[0].id,
    title: (input.title ?? '').trim() || null,
    slug: null,
    body: stripMentions(input.body ?? { version: 1, blocks: [] }),
    images: imagesOf(input.body),
    mentions: mentionsOf(input.body),
    // The settings of publishing (E05-24, ADR-0150): the cover is the author's upload, missing keeps who may comment.
    cover: coverOf(uploads.some((file) => file.id === input.cover) ? input.cover : null),
    comments: input.comments ?? existing?.comments ?? commentDefaultOf(request),
    // Closed to search engines by the author (ADR-0228): missing keeps the choice.
    noIndex: input.noIndex ?? existing?.noIndex ?? false,
    updatedAt: now,
    // An edit after the first publication marks the post «изменено» (E07-09, ADR-0156).
    editedAt: existing?.publishedAt ? now : (existing?.editedAt ?? null),
  }
  if (byCoAuthor) for (const kept of ['blogId', 'cover', 'comments', 'noIndex']) fields[kept] = existing[kept]
  const saved = existing
    ? Object.assign(existing, fields, { revision: (existing.revision ?? 1) + 1 })
    : {
        id: postId,
        revision: 1,
        authorAccountId: account,
        status: 'draft',
        origin: 'native',
        source: null,
        createdAt: now,
        publishedAt: null,
        viewCount: 0,
        // The section «Черновики» (E04-11) lists a client's drafts only: tests run in parallel against this one fake.
        client: clientOf(request),
        // A reply names a published post once, when the draft is made (E07-10, ADR-0163).
        replyToPostId:
          (posts.find((item) => item.id === input.replyToPostId) ?? written.get(input.replyToPostId))
            ?.status === 'published'
            ? input.replyToPostId
            : null,
        ...fields,
      }
  written.set(saved.id, saved)
  // A saved edit of the published post is a version; a draft's autosaves are not (ADR-0156).
  if (existing?.status === 'published') recordVersion(saved, 'edited', null, byCoAuthor)
  return send(response, existing ? 200 : 201, saved)
}

// The history of versions (E07-09, ADR-0156): GET /api/v1/posts/{id}/versions, GET …/versions/{n} and POST
// …/versions/{n}/restore of a written post by its author; a version keeps the title and the body, and bringing one
// back is a new version. The seeded posts have no history.
const postVersions = new Map() // post id -> versions, oldest first

function recordVersion(post, kind, restoredFrom = null, byCoAuthor = false) {
  const versions = postVersions.get(post.id) ?? []
  versions.push({
    number: (versions.at(-1)?.number ?? 0) + 1,
    kind,
    restoredFrom,
    createdAt: new Date().toISOString(),
    title: post.title,
    body: structuredClone(post.body),
    revision: post.revision ?? 1,
    byCoAuthor,
    coAuthor: byCoAuthor ? post.coAuthor : null,
  })
  postVersions.set(post.id, versions.slice(-50))
}

const plainText = (html) =>
  String(html ?? '')
    .replace(/<br\s*\/?>/gi, ' ')
    .replace(/<[^>]*>/g, '')
    .replace(/&nbsp;/g, ' ')
    .trim()

const blockTexts = (body) =>
  (body?.blocks ?? []).map((block) => ({
    id: block.id ?? '',
    type: block.type ?? '',
    text: [
      block.data?.text,
      block.data?.caption,
      ...(Array.isArray(block.data?.items) ? block.data.items : []),
    ]
      .filter((field) => typeof field === 'string')
      .map(plainText)
      .filter((text) => text !== '')
      .join('\n'),
  }))

// The statistics of a post (E16-19, ADR-0251): GET /api/v1/posts/{id}/stats of the signed-in author's post, someone
// else's is 403. Every day of the period has 10 impressions, 3 openings and 1 read-through, so the totals show which
// period was asked for; a post from Telegram has openings from Telegram.
function postStats(request, response, url, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const post = written.get(id) ?? posts.find((item) => item.id === id)
  if (!post) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  if (post.authorAccountId !== account) return send(response, 403, { status: 403, code: 'posts.not_author' })
  const shift = (day, by) =>
    new Date(Date.parse(`${day}T00:00:00Z`) + by * 86_400_000).toISOString().slice(0, 10)
  const to = url.searchParams.get('to') ?? new Date(Date.now() + 3 * 3_600_000).toISOString().slice(0, 10)
  const from = url.searchParams.get('from') ?? shift(to, -29)
  const days = []
  for (let day = from; day <= to && days.length < 366; day = shift(day, 1))
    days.push({ day, impressions: 10, opens: 3, readThroughs: 1 })
  const opens = days.length * 3
  const telegram = post.origin === 'telegram'
  return send(response, 200, {
    postId: post.id,
    title: post.title,
    origin: post.origin ?? 'native',
    publishedAt: post.publishedAt ?? null,
    viewCount: 1234,
    from,
    to,
    available: true,
    impressions: days.length * 10,
    opens,
    readThroughs: days.length,
    days,
    sources: telegram
      ? [
          { source: 'telegram', opens: opens - days.length },
          { source: 'feed', opens: days.length },
        ]
      : [{ source: 'feed', opens }],
  })
}

// The showcase of achievements (E16-14, ADR-0260): GET /api/v1/achievements/blogs/{id}. Anna earned the first post and
// the first comment; every other person has none yet; a topic is 404. Only the owner asks (the 401 and 403 are tested by
// the backend, AchievementApiTests); the page of a visitor does not ask.
function blogAchievements(response, id) {
  const blog = blogs.find((item) => item.id === id)
  if (!blog || blog.type !== 'personal')
    return send(response, 404, { status: 404, code: 'achievements.blog_not_found' })
  const items =
    blog.nickname === 'anna'
      ? [
          {
            key: 'first-post',
            title: 'Первая статья',
            description: 'Опубликовал первый пост.',
            awardedAt: '2026-03-20T10:00:00Z',
          },
          {
            key: 'first-comment',
            title: 'Первый комментарий',
            description: 'Написал первый комментарий.',
            awardedAt: '2026-03-21T10:00:00Z',
          },
        ]
      : []
  return send(response, 200, { items })
}

// The statistics of a blog (E16-20, ADR-0252): GET /api/v1/blogs/{id}/stats of the signed-in owner's blog or topic,
// someone else's is 403. Every day of the period has 10 impressions, 4 openings, 1 read-through and one new subscriber,
// so the totals show which period was asked for; the top posts are three, the first one titled like a formula.
function blogStats(request, response, url, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const blog = blogs.find((item) => item.id === id)
  if (!blog) return send(response, 404, { status: 404, code: 'posts.blog_not_found' })
  if (blog.owner !== account) return send(response, 403, { status: 403, code: 'posts.not_blog_owner' })
  const shift = (day, by) =>
    new Date(Date.parse(`${day}T00:00:00Z`) + by * 86_400_000).toISOString().slice(0, 10)
  const to = url.searchParams.get('to') ?? new Date(Date.now() + 3 * 3_600_000).toISOString().slice(0, 10)
  const from = url.searchParams.get('from') ?? shift(to, -29)
  const days = []
  for (let day = from; day <= to && days.length < 366; day = shift(day, 1))
    days.push({ day, impressions: 10, opens: 4, readThroughs: 1, newSubscribers: 1 })
  const opens = days.length * 4
  return send(response, 200, {
    blogId: blog.id,
    kind: blog.type,
    from,
    to,
    available: true,
    impressions: days.length * 10,
    opens,
    readThroughs: days.length,
    subscribers: 250,
    newSubscribers: days.length,
    days,
    topPosts: [
      {
        postId: '0195f3a0-0000-7000-8000-0000000000f1',
        title: '=Про котов; и собак',
        publishedAt: '2026-11-20T10:00:00Z',
      },
      {
        postId: '0195f3a0-0000-7000-8000-0000000000f2',
        title: 'Город зимой',
        publishedAt: '2026-11-25T10:00:00Z',
      },
      { postId: '0195f3a0-0000-7000-8000-0000000000f3', title: null, publishedAt: null },
    ].map((post, index) => ({
      ...post,
      opens: opens - index * days.length,
      impressions: days.length * 5,
      readThroughs: 0,
    })),
  })
}

async function versionsOf(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id, number, restore] =
    url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/versions(?:\/(\d+))?(\/restore)?$/) ?? []
  if (posts.some((item) => item.id === id))
    return send(response, 403, { status: 403, code: 'posts.not_author' })
  const existing = written.get(id)
  if (!existing || existing.authorAccountId !== account)
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const versions = postVersions.get(id) ?? []
  const current = (version) => version.revision === (existing.revision ?? 1)
  if (!number)
    return send(response, 200, {
      items: [...versions].reverse().map((version) => ({
        number: version.number,
        kind: version.kind,
        restoredFrom: version.restoredFrom,
        createdAt: version.createdAt,
        title: version.title,
        words: blockTexts(version.body)
          .map((block) => block.text)
          .join(' ')
          .split(/\s+/)
          .filter(Boolean).length,
        current: current(version),
        byCoAuthor: version.byCoAuthor,
        coAuthor: version.coAuthor,
      })),
      cap: 50,
    })
  const version = versions.find((item) => item.number === Number(number))
  if (!version) return send(response, 404, { status: 404, code: 'posts.version_not_found' })
  if (!restore)
    return send(response, 200, {
      number: version.number,
      kind: version.kind,
      restoredFrom: version.restoredFrom,
      createdAt: version.createdAt,
      title: version.title,
      body: version.body,
      cover: null,
      comments: 'everyone',
      blocks: blockTexts(version.body),
      current: current(version),
      dropsPolls: false,
    })
  if (existing.status !== 'published')
    return send(response, 409, { status: 409, code: 'posts.not_published' })
  const input = JSON.parse((await readBody(request)) || '{}')
  if (input.expectedRevision != null && input.expectedRevision !== (existing.revision ?? 1))
    return send(response, 409, { status: 409, code: 'posts.revision_conflict' })
  const now = new Date().toISOString()
  Object.assign(existing, {
    title: version.title,
    body: structuredClone(version.body),
    updatedAt: now,
    editedAt: now,
    revision: (existing.revision ?? 1) + 1,
  })
  recordVersion(existing, 'restored', version.number)
  return send(response, 200, pinnedView(request, existing))
}

// The co-author (E07-13, ADR-0232): PUT and DELETE /api/v1/posts/{id}/co-author and POST …/accept of a written post. The
// author invites by nickname; the invitation is shown to the two of them alone. A nickname nobody has is a field error,
// `irina` cannot be invited, `outage` fails as an unavailable API would. Once accepted, the post is in both blogs' feeds
// of the client that wrote it only, so parallel tests keep the seeded feeds.
const coAuthorInvitations = new Map() // post id -> the invited blog

function invitationView(request, post) {
  const invited = coAuthorInvitations.get(post.id)
  const reader = subject(request)
  if (!invited || (reader !== post.authorAccountId && reader !== invited.owner)) return {}
  return { coAuthorInvitation: { forReader: reader === invited.owner, person: feedBlog(invited) } }
}

const coAuthoredBy = (request) =>
  [...written.values()].filter(
    (post) => post.coAuthorAccountId && post.status === 'published' && post.client === clientOf(request),
  )

async function coAuthor(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\//) ?? []
  const existing = written.get(id)
  if (!existing) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const own = existing.authorAccountId === account
  const invited = coAuthorInvitations.get(id)
  const view = () => ({ ...pinnedView(request, existing), ...invitationView(request, existing) })
  if (request.method === 'PUT') {
    if (!own) return send(response, 403, { status: 403, code: 'posts.not_author' })
    const { nickname } = JSON.parse((await readBody(request)) || '{}')
    if (nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
    if (nickname === 'irina') return send(response, 403, { status: 403, code: 'posts.co_author_unavailable' })
    const blog = blogs.find((item) => item.type === 'personal' && item.nickname === nickname)
    if (!blog)
      return send(response, 400, {
        status: 400,
        code: 'validation',
        errors: { nickname: ['Человека с таким адресом нет.'] },
      })
    if (invited || existing.coAuthorAccountId)
      return send(response, 409, { status: 409, code: 'posts.co_author_taken' })
    coAuthorInvitations.set(id, blog)
    return send(response, 200, view())
  }
  if (request.method === 'POST') {
    if (invited?.owner !== account)
      return send(response, 404, { status: 404, code: 'posts.co_author_invitation_not_found' })
    coAuthorInvitations.delete(id)
    Object.assign(existing, { coAuthorAccountId: account, coAuthor: feedBlog(invited) })
    return send(response, 200, view())
  }
  const coAuthored = existing.coAuthorAccountId === account
  if (!own && !coAuthored && invited?.owner !== account)
    return send(response, 404, { status: 404, code: 'posts.co_author_invitation_not_found' })
  coAuthorInvitations.delete(id)
  if (own || coAuthored) Object.assign(existing, { coAuthorAccountId: null, coAuthor: null })
  return send(response, 204)
}

// Deleting (E07-05): DELETE /api/v1/posts/{id} of a written post by its author; the post is then not found. A seeded
// post of another author is refused as by the API (posts.not_author), and the seeded posts stay for the other tests.
function deletePost(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const [, id] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)$/) ?? []
  if (posts.some((item) => item.id === id))
    return send(response, 403, { status: 403, code: 'posts.not_author' })
  const existing = written.get(id)
  if (!existing || existing.authorAccountId !== account)
    return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  written.delete(id)
  dropTelegramProposal(id)
  return send(response, 204)
}

// The section «Черновики» (E04-11, ADR-0132): GET /api/v1/posts/drafts — the signed-in author's drafts written from
// the same client address, last edited first, page by page with a cursor (an offset here), as DraftListEndpoints.
const draftTextOf = (body) =>
  (body?.blocks ?? [])
    .map((block) =>
      String(block?.data?.text ?? '')
        .replace(/<[^>]*>|&nbsp;/g, ' ')
        .replace(/\s+/g, ' ')
        .trim(),
    )
    .filter(Boolean)
    .join(' ')

function ownDrafts(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const limit = Number(url.searchParams.get('limit') ?? 20)
  const offset = Number(url.searchParams.get('cursor') ?? 0)
  const drafts = [...written.values()]
    .filter((p) => p.status === 'draft' && p.authorAccountId === account && p.client === clientOf(request))
    .sort((a, b) => b.updatedAt.localeCompare(a.updatedAt) || b.id.localeCompare(a.id))
  const items = drafts.slice(offset, offset + limit).map((p) => ({
    id: p.id,
    blogId: p.blogId,
    title: p.title,
    excerpt: draftTextOf(p.body).slice(0, 200),
    createdAt: p.createdAt,
    updatedAt: p.updatedAt,
    revision: p.revision ?? 1,
    publishedAt: p.publishedAt ?? null,
  }))
  const next = offset + limit < drafts.length ? String(offset + limit) : null
  return send(response, 200, { items, nextCursor: next })
}

const topics = () =>
  blogs.filter((blog) => blog.type === 'topic').map(({ id, name, nickname }) => ({ id, name, nickname }))

// Creating a topic (E11-11, ADR-0084): POST /api/v1/topics with the API's answers. A created topic is found by its
// address and has an empty feed, but stays out of GET /api/v1/topics (tests run in parallel against this one fake);
// the limit counts the topics of one client address (`x-forwarded-for`). The name of a stored topic is taken, the
// address `settings` is reserved, the name `сбой` fails as an unavailable API would, and the address `unconfirmed`
// answers as for an account without a confirmed email. The real rules are the backend's (TopicCreateApiTests).
const createdTopics = [] // { client, ...blog }
const topicLimit = 2
const addressForm = /^[a-z][a-z0-9_]{2,31}$/

async function createTopic(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  const name = clean(input.name)
  const nickname = String(input.nickname ?? '')
    .trim()
    .toLowerCase()
  if (name === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  if (nickname === 'unconfirmed') return send(response, 403, { status: 403, code: 'email_not_confirmed' })
  const client = clientOf(request)
  if (createdTopics.filter((topic) => topic.client === client).length >= topicLimit)
    return send(response, 409, {
      status: 409,
      code: 'blogs.topic_limit_reached',
      detail: `Одному аккаунту можно создать не больше ${topicLimit} тем.`,
    })
  const all = [...blogs, ...createdTopics]
  const errors = {}
  if (length(name) < 2 || length(name) > 25) errors.name = ['Название — от 2 до 25 символов.']
  else if (all.some((blog) => blog.type === 'topic' && blog.name?.toLowerCase() === name.toLowerCase()))
    errors.name = ['Тема с таким названием уже есть.']
  if (!addressForm.test(nickname))
    errors.nickname = ['Адрес — от 3 до 32 латинских букв, цифр и _, начинается с буквы.']
  else if (nickname === 'settings') errors.nickname = ['Такой адрес выбрать нельзя.']
  else if (all.some((blog) => blog.nickname === nickname))
    errors.nickname = ['Этот адрес уже занят блогом или темой.']
  if (Object.keys(errors).length > 0)
    return send(response, 400, { status: 400, code: 'validation_failed', errors })
  const topic = {
    client,
    id: randomUUID(),
    owner,
    type: 'topic',
    name,
    nickname,
    description: clean(input.description),
    registeredAt: null,
  }
  createdTopics.push(topic)
  return send(response, 201, { id: topic.id, name, nickname })
}
// The topic catalogue and the menu's topics (E11-02, ADR-0088): GET /api/v1/topics/catalog, the stored topics with
// their subscribers (as the profile counts them), the most followed first and then the newest, searched by name or
// address, a page of `limit` (20 by default) with an opaque cursor; with `order=activity` (E14-05, ADR-0220) the most posts
// of 30 days come first. The search `сбой поиска` fails as an unavailable API would. GET /api/v1/topics/menu gives a person's subscribed topics by name, or the popular ones. The real rules
// are the backend's (TopicCatalogApiTests).
const menuSize = 10
// The posts of the last 30 days (ADR-0220): «Наука» is livelier than «Книги», which more people follow.
const recentPosts = { books: 3, science: 12 }

function topicCards(request) {
  return blogs
    .filter((blog) => blog.type === 'topic')
    .map(({ id, name, nickname, description }) => ({
      id,
      name,
      nickname,
      description,
      subscriberCount: subscriptionFields({ id, nickname, type: 'topic' }, request).subscriberCount,
      recentPostCount: recentPosts[nickname] ?? 0,
      subscribed: subscriptionFields({ id, nickname, type: 'topic' }, request).subscribed,
    }))
    .sort((a, b) => b.subscriberCount - a.subscriberCount || b.id.localeCompare(a.id))
}

function topicCatalog(request, response, url) {
  const q = (url.searchParams.get('q') ?? '').trim().replace(/\s+/g, ' ').toLowerCase()
  if (q.length > 50)
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { q: ['Поиск — не длиннее 50 символов.'] },
    })
  const order = url.searchParams.get('order') ?? 'subscribers'
  if (order !== 'subscribers' && order !== 'activity') return searchProblem(response, 'order')
  if (q === 'сбой поиска') return send(response, 500, { status: 500, code: 'internal' })
  const cards = topicCards(request)
  if (order === 'activity')
    cards.sort((a, b) => b.recentPostCount - a.recentPostCount || b.id.localeCompare(a.id))
  const found = cards.filter(
    (topic) => !q || topic.name.toLowerCase().includes(q) || topic.nickname.includes(q),
  )
  const limit = Number(url.searchParams.get('limit') ?? 20)
  const cursor = url.searchParams.get('cursor')
  const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
  const items = found.slice(start, start + limit)
  const next = start + limit < found.length ? Buffer.from(String(start + limit)).toString('base64url') : null
  return send(response, 200, { items, nextCursor: next })
}

function topicMenu(request, response) {
  const own = subject(request) ? subscribedBy(request) : new Set()
  const subscribed = blogs
    .filter((blog) => blog.type === 'topic' && own.has(blog.id))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru'))
    .slice(0, menuSize)
    .map(({ id, name, nickname }) => ({ id, name, nickname }))
  if (subscribed.length > 0) return send(response, 200, { source: 'subscriptions', topics: subscribed })
  const popular = topicCards(request)
    .slice(0, menuSize)
    .map(({ id, name, nickname }) => ({ id, name, nickname }))
  return send(response, 200, { source: 'popular', topics: popular })
}

// The fresh feed (E08-01): GET /api/v1/feeds/fresh, the posts above newest first (by publishedAt, then id), two per
// page so the e2e test reaches a second page. The cursor is opaque to the client, as the API's (ADR-0006).
const feedPageSize = 2

// The feed of one blog (E11-01): GET /api/v1/feeds/blogs/{blogId}, the same pages for the posts of that blog only;
// the post the client pinned there (E04-07) leads the first page marked `pinned` and is not repeated below.
function blogFeed(request, response, url) {
  const [, blogId] = url.pathname.match(/^\/api\/v1\/feeds\/blogs\/([^/]+)$/) ?? []
  const blog = [...blogs, ...createdTopics].find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'posts.blog_not_found' })
  if (blog.nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  const pin = pinOf(request, blogId)
  const pinned = pin ? posts.find((item) => item.id === pin.postId) : null
  return freshFeed(
    request,
    response,
    url,
    (post) =>
      (post.blogId === blogId || (blog.type === 'personal' && post.coAuthorAccountId === blog.owner)) &&
      post.id !== pinned?.id,
    [...repostsBy(request), ...coAuthoredBy(request)],
    pinned ? { ...feedItem({ ...pinned, pinnedAt: pin.at }), pinned: true } : null,
  )
}

// The sitemap (E17-02, ADR-0208): GET /api/v1/sitemap/posts and /{month}/{number}, the posts above two per part, and
// GET /api/v1/sitemap/blogs and /{number}, the blogs and topics with a name or a nickname in one part. What is left out
// of them is the backend's (PostSitemapApiTests, BlogSitemapApiTests).
const sitemapPartSize = 2

function sitemap(response, url) {
  const [, kind, part] = url.pathname.match(/^\/api\/v1\/sitemap\/(posts|blogs)(?:\/(.+))?$/) ?? []
  const missing = () => send(response, 404, { status: 404, code: `${kind}.sitemap_part_not_found` })
  const address = ({ id, type, nickname }) => ({ id, type, nickname })
  if (kind === 'blogs') {
    if (!part) return send(response, 200, { parts: 1 })
    return part === '1'
      ? send(response, 200, blogs.filter((blog) => blog.name || blog.nickname).map(address))
      : missing()
  }
  if (kind !== 'posts') return send(response, 404, { status: 404, code: 'not_found' })
  const parts = new Map()
  for (const month of new Set(posts.map((post) => post.publishedAt.slice(0, 7)))) {
    const published = posts.filter((post) => post.publishedAt.startsWith(month))
    for (let start = 0; start < published.length; start += sitemapPartSize)
      parts.set(
        `${month}/${start / sitemapPartSize + 1}`,
        published.slice(start, start + sitemapPartSize).map((post) => ({
          id: post.id,
          slug: post.slug,
          blog: address(blogs.find((blog) => blog.id === post.blogId)),
          modifiedAt: post.publishedAt,
        })),
      )
  }
  if (part) return parts.has(part) ? send(response, 200, parts.get(part)) : missing()
  return send(
    response,
    200,
    [...parts].map(([name, [first]]) => ({
      month: name.split('/')[0],
      number: Number(name.split('/')[1]),
      modifiedAt: first.modifiedAt,
    })),
  )
}

// The feed of a hashtag (E11-08, ADR-0120): GET /api/v1/feeds/tags/{tag}, the same pages for the posts whose text has
// the tag in any case. The tag `сбой` is a failing API; a word that is not a tag is refused as the API does.
function tagFeed(request, response, url) {
  const [, raw] = url.pathname.match(/^\/api\/v1\/feeds\/tags\/([^/]+)$/) ?? []
  const tag = decodeURIComponent(raw ?? '')
    .replace(/^#/, '')
    .toLowerCase()
  if (!/^[\p{L}\p{M}\p{N}_]{1,64}$/u.test(tag) || !/\p{L}/u.test(tag))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { tag: ['invalid'] } })
  if (tag === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  if (tag === 'видео') return send(response, 200, { items: videoPosts.map(feedItem), nextCursor: null })
  const word = new RegExp(`(?<![\\p{L}\\p{M}\\p{N}_&#])#${tag}(?![\\p{L}\\p{M}\\p{N}_])`, 'iu')
  const carries = (post) => post.body.blocks.some((block) => word.test(String(block.data?.text ?? '')))
  return freshFeed(request, response, url, carries, repostsBy(request))
}

// «Моя лента» (E08-04, ADR-0089): GET /api/v1/feeds/my, the same pages for the posts of the blogs and topics the client
// is subscribed to (kept per client address, see the subscriptions below) and of the people whose blogs it follows.
function myFeed(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const own = subscribedBy(request)
  const followed = new Set(
    blogs.filter((blog) => blog.type === 'personal' && own.has(blog.id)).map((blog) => blog.owner),
  )
  const only = (post) => own.has(post.blogId) || followed.has(post.authorAccountId)
  const arrived = [...repostsBy(request), ...publishedHere(request)]
  const sort = url.searchParams.get('sort') ?? 'date'
  if (!myFeedSorts.includes(sort))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { sort: ['invalid'] } })
  if (sort === 'date') return freshFeed(request, response, url, only, arrived)
  // By hotness (E08-04a): the order of «Популярное», then what the test itself published or reposted.
  return orderedFeed(request, response, url, [posts[2], posts[0], posts[1], ...arrived].filter(only))
}
const myFeedSorts = ['date', 'popular']

// The posts published from the editor by a test with its own client address (E17-07, e2e/journeys.spec.ts): «Свежее»
// and «Моя лента» of that address show them as the API's would; other addresses and the tests without one never do.
function publishedHere(request) {
  const client = clientOf(request)
  if (!client) return []
  return [...written.values()].filter(
    (post) => post.client === client && post.status === 'published' && !post.coAuthorAccountId,
  )
}

// The rating filter of the fresh feed (E08-07, ADR-0106): `minRating` keeps the posts the others' likes rate at least
// that much (none of the posts above reaches +5, every one reaches −10); another value is refused as the API does.
const freshThresholds = ['-10', '5', '10']

// What both main feeds, «Свежее» and «Популярное», do with the posts for this client.
function mainFeed(request) {
  // The post the editorial staff pinned on the main feeds (E07-14, ADR-0194) leads the first page whatever the
  // threshold, marked `pinned`, and is not repeated below.
  const pinnedId = homePins.get(clientOf(request))
  const pinned = pinnedId ? posts.find((post) => post.id === pinnedId) : null
  const leading = pinned
    ? { ...feedItem({ ...pinned, editorial: true, homePinned: true }), pinned: true }
    : null
  const kept = (post) => post.id !== pinned?.id
  const warned = (post) => {
    const moderationWarning = warningOf(request, post.id)
    return moderationWarning ? { ...post, moderationWarning } : post
  }
  return { leading, kept, shownAs: warned }
}

function filteredFreshFeed(request, response, url) {
  const threshold = url.searchParams.get('minRating')
  const arrived = [...(arrivals.get(clientOf(request)) ?? []), ...publishedHere(request)]
  const { leading, kept, shownAs } = mainFeed(request)
  if (threshold === null) return freshFeed(request, response, url, kept, arrived, leading, shownAs)
  if (!freshThresholds.includes(threshold))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { minRating: ['invalid'] } })
  const rating = (post) => othersLikes.get(`post:${post.id}`) ?? 0
  return freshFeed(
    request,
    response,
    url,
    (post) => kept(post) && rating(post) >= Number(threshold),
    arrived,
    leading,
    shownAs,
  )
}

// The history of opened posts (E08-10, ADR-0195), kept per client address: post id -> when it was last opened.
const viewedHistory = new Map() // client address -> Map(post id -> ISO time)

function recordViewed(request, postId) {
  const history = viewedHistory.get(clientOf(request)) ?? new Map()
  history.delete(postId)
  history.set(postId, new Date().toISOString())
  viewedHistory.set(clientOf(request), history)
}

/** The posts the client opened when it hides them from the feeds; none otherwise. */
function hiddenViewed(request) {
  if (!subject(request) || !feedPreferences.get(clientOf(request))?.hideViewed) return new Set()
  return new Set(viewedHistory.get(clientOf(request))?.keys() ?? [])
}

// «Просмотренные»: GET /api/v1/feeds/viewed, the client's opened posts, the latest opening first, two per page like the
// fresh feed; DELETE clears the history. Only the signed-in owner.
function viewedFeed(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const order = [...(viewedHistory.get(clientOf(request))?.keys() ?? [])].reverse()
  const opened = order.map((id) => posts.find((post) => post.id === id)).filter(Boolean)
  const cursor = url.searchParams.get('cursor')
  const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
  if (!Number.isInteger(start) || start < 0)
    return send(response, 400, { status: 400, code: 'invalid_cursor' })
  const end = start + feedPageSize
  const nextCursor = end < opened.length ? Buffer.from(String(end)).toString('base64url') : null
  return send(response, 200, { items: opened.slice(start, end).map(feedItem), nextCursor })
}

function clearViewed(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  viewedHistory.delete(clientOf(request))
  return send(response, 204)
}

// The materials of the platform (E07-14, ADR-0194), marked in the admin panel on the real platform: POST
// /__editorial?client=<address> with `{ postIds }` marks those posts for the client, the latest marked first; `[]`
// marks none. Without it a client sees no materials, so the widget above the feeds is not shown.
const editorialMarks = new Map() // client address -> post ids

// The widget «Материалы редакции» (E08-11, ADR-0196): GET /api/v1/feeds/editorial, the client's marked posts that are
// published, up to `limit` (1 to 10, 5 by default).
function editorialFeed(request, response, url) {
  const limit = Number(url.searchParams.get('limit') ?? 5)
  if (!Number.isInteger(limit) || limit < 1 || limit > 10)
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { limit: ['Число материалов — от 1 до 10.'] },
    })
  const marked = (editorialMarks.get(clientOf(request)) ?? [])
    .map((id) => posts.find((post) => post.id === id))
    .filter((post) => post && post.status === 'published')
    .slice(0, limit)
  return send(response, 200, { posts: marked.map((post) => feedItem({ ...post, editorial: true })) })
}

// The pin of the editorial staff on the main feeds (E07-14, ADR-0194), set by the admin panel on the real platform:
// POST /__home-pin?client=<address> with `{ postId }` pins that post for the client's feeds, `{ postId: null }` unpins.
const homePins = new Map() // client address -> post id

// The moderation warning over a post (E15-06, ADR-0198), put by a moderator in the admin panel on the real platform:
// POST /__warning?client=<address> with `{ postId, text }` warns that post for the client's post page and fresh feed,
// `{ postId, text: null }` takes it off.
const warnings = new Map() // client address -> Map(post id -> text)

function warningOf(request, postId) {
  return warnings.get(clientOf(request))?.get(postId) ?? null
}

// «Показать новые» (E08-08, ADR-0108): POST /__fresh-arrival?client=<address> with `{ title }` publishes a post, rated 0,
// that only the fresh feed of that client address shows, so a test sees a new post and the other tests do not. It is by
// Анна, with `author: 'boris'` by Борис.
const arrivals = new Map() // client address -> posts

function freshArrival(client, input) {
  const now = new Date().toISOString()
  const arrived = {
    ...posts[0],
    id: randomUUID(),
    ...(input.author === 'boris' ? { blogId: blogs[1].id, authorAccountId: blogs[1].owner } : {}),
    title: input.title ?? 'Новый пост',
    slug: null,
    body: {
      version: 1,
      blocks: [{ id: 'b1', type: 'paragraph', data: { text: input.title ?? 'Новый пост' } }],
    },
    createdAt: now,
    updatedAt: now,
    publishedAt: now,
    viewCount: 0,
  }
  arrivals.set(client, [...(arrivals.get(client) ?? []), arrived])
  return arrived
}

function freshFeed(
  request,
  response,
  url,
  only = () => true,
  arrived = [],
  leading = null,
  shownAs = (post) => post,
) {
  const sorted = [...posts, ...arrived]
    .filter(only)
    .sort((a, b) => b.publishedAt.localeCompare(a.publishedAt) || b.id.localeCompare(a.id))
  return orderedFeed(request, response, url, sorted, leading, shownAs)
}

// Whether this reader gets the post (ADR-0091, ADR-0119, ADR-0195): the authors they blocked, the posts and topics they
// hid and, with «Скрывать просмотренные», the posts they opened are left out; a guest gets every post. A blog's or a
// topic's own page keeps the hidden topic and the opened posts.
function shownTo(request, url) {
  const reader = subject(request)
  const ownPage = url.pathname.startsWith('/api/v1/feeds/blogs/')
  const blocked = blockedAuthors(request)
  const hidden = (reader && hiddenLists.get(clientOf(request))) || { posts: [], topics: [] }
  const viewed = ownPage ? new Set() : hiddenViewed(request)
  return ({ post }) =>
    !blocked.has(post.authorAccountId) &&
    !viewed.has(post.id) &&
    !hidden.posts.some((entry) => entry.postId === post.id) &&
    (ownPage || !hidden.topics.some((entry) => entry.blogId === post.blogId))
}

// One page of the posts already in the feed's order, with the pinned post before those of the first page. The reader's
// exclusions apply to the page after it is cut, as in the API: it may come short, even empty, with a cursor.
function orderedFeed(request, response, url, sorted, leading = null, shownAs = (post) => post) {
  const cursor = url.searchParams.get('cursor')
  const start = cursor ? Number(Buffer.from(cursor, 'base64url').toString()) : 0
  if (!Number.isInteger(start) || start < 0)
    return send(response, 400, { status: 400, code: 'invalid_cursor' })
  const end = start + feedPageSize
  const nextCursor = end < sorted.length ? Buffer.from(String(end)).toString('base64url') : null
  const items = sorted.slice(start, end).map((post) => feedItem(shownAs(post)))
  const page = leading && start === 0 ? [leading, ...items] : items
  return send(response, 200, { items: page.filter(shownTo(request, url)), nextCursor })
}

// The tops (E08-06, ADR-0104): GET /api/v1/feeds/top/{period}, the posts published within the period by the others'
// likes, then newest, two per page like the fresh feed. The periods count back from a fixed moment, so the e2e tests
// do not depend on the clock: the posts above (20 November) are within a week of it but not within a day, and a post
// published during a test is after it, so only in «all time» (the day stays empty for the test of the empty period).
const topNow = Date.parse('2026-11-23T00:00:00Z')
const topDays = { day: 1, week: 7, month: 30, year: 365, all: null }

function topFeed(request, response, url) {
  const [, period] = url.pathname.match(/^\/api\/v1\/feeds\/top\/([^/]+)$/) ?? []
  if (!Object.hasOwn(topDays, period ?? ''))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { period: ['invalid'] } })
  const days = topDays[period]
  const since = days === null ? -Infinity : topNow - days * 24 * 60 * 60 * 1000
  const until = days === null ? Infinity : topNow
  const likes = (post) => othersLikes.get(`post:${post.id}`) ?? 0
  const sorted = posts
    .filter(
      (post) =>
        post.publishedAt && Date.parse(post.publishedAt) >= since && Date.parse(post.publishedAt) <= until,
    )
    .sort(
      (a, b) => likes(b) - likes(a) || b.publishedAt.localeCompare(a.publishedAt) || b.id.localeCompare(a.id),
    )
  return orderedFeed(request, response, url, sorted)
}

// «Популярное» (E08-05a, ADR-0086): GET /api/v1/feeds/popular, the posts above in a fixed order of hotness that is not the
// order of the fresh feed («Книги осени», «Привет, мир», the short post), two per page like it. The pinned post and
// «Скрывать просмотренные» are those of the fresh feed.
function popularFeed(request, response, url) {
  const { leading, kept, shownAs } = mainFeed(request)
  return orderedFeed(request, response, url, [posts[2], posts[0], posts[1]].filter(kept), leading, shownAs)
}

// A feed item carries the author's personal blog and the post's topic (E08-02, ADR-0052).
// The mark of authenticity (E16-09, ADR-0259) stands beside the name of a blog the administration verified.
const feedBlog = ({ id, type, name, nickname, verified }) => ({
  id,
  type,
  name,
  nickname,
  avatarSources: [],
  verified: Boolean(verified),
})

function feedItem(post) {
  const author = blogs.find((blog) => blog.type === 'personal' && blog.owner === post.authorAccountId)
  const topic = blogs.find((blog) => blog.type === 'topic' && blog.id === post.blogId)
  const reposted = post.repostOfPostId ? posts.find((item) => item.id === post.repostOfPostId) : null
  const original = reposted ? feedItem(reposted) : null
  return {
    post,
    author: author ? feedBlog(author) : null,
    topic: topic ? feedBlog(topic) : null,
    bestComment: post.repostOfPostId ? null : bestComment(post.id),
    original: original ? { post: original.post, author: original.author, topic: original.topic } : null,
  }
}

// Reposts (E10-08, ADR-0117): POST and GET /api/v1/posts/{id}/reposts. A signed-in client's reposts are kept per
// client address, so parallel tests never see each other's; the post «Привет, мир» has one repost by Борис. A repost
// lands in its author's blog feed and in «Моя лента» of the blog's subscribers with the original inside. Reposting one's own post is 403, again 409, a text longer
// than 1000 characters 400, the text «сбой» fails as an unavailable API would.
const ownReposts = new Map() // client address -> reposts, the newest first
function repostPost(id, account, postId, text, at) {
  const blog = blogs.find((item) => item.type === 'personal' && item.owner === account) ?? blogs[0]
  return {
    id,
    blogId: blog.id,
    authorAccountId: account,
    title: null,
    slug: null,
    body: { version: 1, blocks: [] },
    status: 'published',
    origin: 'native',
    source: null,
    createdAt: at,
    updatedAt: at,
    publishedAt: at,
    images: {},
    imagePreviews: {},
    viewCount: 0,
    repostOfPostId: postId,
    repostText: text,
  }
}

const seededReposts = [
  repostPost(
    '0195f3a0-0000-7000-8000-0000000000d1',
    blogs[1].owner,
    '0195f3a0-0000-7000-8000-0000000000c1',
    'Хороший пост, почитайте.',
    '2026-11-21T10:00:00Z',
  ),
]

/** The seeded reposts and the client's own, the newest first. */
function repostsBy(request) {
  return [...(ownReposts.get(clientOf(request)) ?? []), ...seededReposts]
}

function repostView(repost) {
  const author = blogs.find((blog) => blog.type === 'personal' && blog.owner === repost.authorAccountId)
  return {
    id: repost.id,
    authorAccountId: repost.authorAccountId,
    author: author ? feedBlog(author) : null,
    text: repost.repostText,
    publishedAt: repost.publishedAt,
  }
}

async function repostsRoute(request, response, postId) {
  const original = posts.find((item) => item.id === postId) ?? written.get(postId)
  if (request.method === 'GET') {
    if (!original) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
    const items = repostsBy(request)
      .filter((repost) => repost.repostOfPostId === postId)
      .map(repostView)
    return send(response, 200, { items, nextCursor: null })
  }
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (!original) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  if (original.authorAccountId === account)
    return send(response, 403, { status: 403, code: 'posts.repost_own_post' })
  const { text = null } = JSON.parse((await readBody(request)) || '{}')
  if (text === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  if (typeof text === 'string' && text.trim().length > 1000)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { text: ['too long'] } })
  const mine = ownReposts.get(clientOf(request)) ?? []
  if (mine.some((repost) => repost.repostOfPostId === postId && repost.authorAccountId === account))
    return send(response, 409, { status: 409, code: 'posts.already_reposted' })
  const cleaned = typeof text === 'string' && text.trim() !== '' ? text.trim() : null
  const repost = repostPost(randomUUID(), account, postId, cleaned, new Date().toISOString())
  ownReposts.set(clientOf(request), [repost, ...mine])
  return send(response, 201, repost)
}

// The best comment of a card (E08-15, ADR-0062), as CommentDirectory.BestShownAsync chooses it: the most liked shown
// comment, the earlier among equals; its text cut to 300 characters with «…».
const excerptLength = 300

function bestComment(postId) {
  const likesOf = (comment) => othersLikes.get(`comment:${comment.id}`) ?? 0
  const [best] = comments
    .filter((comment) => comment.postId === postId && !comment.deleted)
    .sort((a, b) => likesOf(b) - likesOf(a) || a.createdAt.localeCompare(b.createdAt))
  if (!best) return null
  const author = best.authorAccountId
    ? blogs.find((blog) => blog.type === 'personal' && blog.owner === best.authorAccountId)
    : null
  const text =
    best.text.length > excerptLength ? `${best.text.slice(0, excerptLength).trimEnd()}…` : best.text
  return {
    id: best.id,
    author: author ? feedBlog(author) : null,
    guestName: best.guest?.name ?? null,
    text,
  }
}

// The widget «Популярные комментарии» (E08-12, ADR-0105): GET /api/v1/comments/popular with its fixed ratings of the
// day — «Вторая ветка» by Борис, then «Первый уровень» by Анна; the guest comment from the channel never enters it. A
// signed-in person does not see the authors they blocked (Борис by default, see blackListOf). The real choice of the
// day, its cache and the guest rule are tested by the backend (PopularCommentApiTests).
const popularRatings = [
  ['Вторая ветка', 4],
  ['Первый уровень', 2],
]

function popularComments(request, response, url) {
  const limit = Number(url.searchParams.get('limit') ?? 5)
  if (!Number.isInteger(limit) || limit < 1 || limit > 10)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { limit: ['invalid'] } })
  const blocked = subject(request) ? new Set(blackListOf(request).map((entry) => entry.accountId)) : new Set()
  const list = popularRatings
    .map(([text, rating]) => ({ comment: comments.find((c) => c.text === text), rating }))
    .filter(({ comment }) => comment && comment.authorAccountId && !blocked.has(comment.authorAccountId))
    .slice(0, limit)
    .map(({ comment, rating }) => {
      const post = posts.find((p) => p.id === comment.postId)
      return {
        id: comment.id,
        postId: post.id,
        postBlogId: post.blogId,
        postTitle: post.title,
        postSlug: post.slug,
        authorAccountId: comment.authorAccountId,
        text: comment.text,
        rating,
        createdAt: comment.createdAt,
      }
    })
  return send(response, 200, { comments: list, authors: commentAuthors(request, list) })
}

// The tab «Комментарии» of a blog and a topic (E09-15, ADR-0114): GET /api/v1/comments/blogs/{blogId}, newest first,
// page by page (the cursor is the offset). A personal blog lists its owner's comments, a topic the comments under its
// posts, guest ones too; a deleted comment never, and a signed-in person does not see the authors they blocked (Борис
// by default). «Наука» has none; «Сбой» fails. The pages, the deleted comments and unpublished posts are tested by the
// backend (BlogCommentApiTests).
function blogComments(request, response, url, blogId) {
  const blog = [...blogs, ...createdTopics].find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'comments.blog_not_found' })
  if (blog.nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  const limit = Number(url.searchParams.get('limit') ?? 20)
  const offset = Number(url.searchParams.get('cursor') ?? 0)
  if (!Number.isInteger(limit) || limit < 1 || limit > 100 || !Number.isInteger(offset) || offset < 0)
    return send(response, 400, { status: 400, code: 'validation_failed' })
  const blocked = subject(request) ? new Set(blackListOf(request).map((entry) => entry.accountId)) : new Set()
  const inBlog = (comment) =>
    blog.type === 'personal'
      ? comment.authorAccountId === blog.owner
      : posts.some((p) => p.id === comment.postId && p.blogId === blog.id)
  const list = comments
    .filter((c) => !c.deleted && inBlog(c) && !(c.authorAccountId && blocked.has(c.authorAccountId)))
    .toSorted((a, b) => b.createdAt.localeCompare(a.createdAt) || b.id.localeCompare(a.id))
  const items = list.slice(offset, offset + limit).map(blogCommentView)
  const next = offset + limit < list.length ? String(offset + limit) : null
  return send(response, 200, { items, nextCursor: next, authors: commentAuthors(request, items) })
}

// A comment with its post, as BlogCommentView gives it (ADR-0114).
function blogCommentView(comment) {
  const post = posts.find((p) => p.id === comment.postId) ?? arabicPost
  return {
    id: comment.id,
    postId: post.id,
    postBlogId: post.blogId,
    postTitle: post.title,
    postSlug: post.slug,
    kind: comment.kind,
    authorAccountId: comment.authorAccountId,
    guest: comment.guest,
    text: comment.text,
    createdAt: comment.createdAt,
    editedAt: comment.editedAt,
  }
}

// Reactions (E10-01, E10-02, ADR-0061, ADR-0101): GET /api/v1/posts/{postId}/reactions, PUT (with a kind of the set)
// and DELETE /api/v1/posts/{postId}/reaction and /api/v1/comments/{id}/reaction, with the server's checks (a signed-in
// account, a kind the set offers, not one's own content, not a guest comment). Others' reactions are fixed likes: three
// on the post in the topic, two on «Вторая ветка». The signed-in person's reactions are kept per client address
// (`x-forwarded-for`), as the profile edits are, so parallel tests never see each other's. A comment the fake does not
// know is one the test has just written: it is the caller's own.
const othersLikes = new Map([
  [`post:${posts[2].id}`, 3],
  [`comment:${comments.find((c) => c.text === 'Вторая ветка').id}`, 2],
])
const ownReactions = new Map() // client address -> Map of `post:<id>` and `comment:<id>` -> kind

function reactionState(request, key, account) {
  const mine = account ? (ownReactions.get(clientOf(request))?.get(key) ?? null) : null
  const counts = new Map()
  if (othersLikes.has(key)) counts.set('like', othersLikes.get(key))
  if (mine) counts.set(mine, (counts.get(mine) ?? 0) + 1)
  const reactions = reactionSet
    .filter((item) => counts.has(item.code))
    .map((item) => ({ kind: item.code, count: counts.get(item.code) }))
  return { reactions, mine }
}

function postReactions(request, response, postId) {
  // A post a test has just published (`written`) has no reactions yet.
  if (!posts.some((item) => item.id === postId) && !written.has(postId))
    return send(response, 404, { status: 404, code: 'reactions.post_not_found' })
  const account = subject(request)
  const keys = new Set([...othersLikes.keys(), ...(ownReactions.get(clientOf(request))?.keys() ?? [])])
  const under = comments.filter((c) => c.postId === postId && keys.has(`comment:${c.id}`))
  return send(response, 200, {
    postId,
    post: reactionState(request, `post:${postId}`, account),
    comments: under.map((c) => ({ commentId: c.id, ...reactionState(request, `comment:${c.id}`, account) })),
  })
}

// Who reacted (E10-04, ADR-0129): GET /api/v1/posts/{postId}/reactors and /api/v1/comments/{id}/reactors. The fixed
// likes are «Оценивший 1…N»; the person's own reaction comes first, as the newest, by their personal blog. Pages are of
// two rows unless `limit` says otherwise, so a test sees «Показать ещё» on the three likes of the post in the topic.
function reactorList(request, response, url, target, id) {
  const known =
    target === 'post'
      ? posts.some((item) => item.id === id) || written.has(id)
      : comments.some((item) => item.id === id)
  if (!known)
    return send(response, 404, {
      status: 404,
      code: target === 'post' ? 'reactions.post_not_found' : 'reactions.comment_not_found',
    })
  const key = `${target}:${id}`
  const reader = subject(request)
  const cards = []
  const mine = reader ? ownReactions.get(clientOf(request))?.get(key) : null
  const own = mine && blogs.find((item) => item.type === 'personal' && item.owner === reader)
  if (own)
    cards.push({ blogId: own.id, name: own.name, nickname: own.nickname, avatarSources: [], kind: mine })
  for (let i = 1; i <= (othersLikes.get(key) ?? 0); i++)
    cards.push({
      blogId: `0195f3a0-0000-7000-8000-${String(910000000000 + i)}`,
      name: `Оценивший ${i}`,
      nickname: `liker${i}`,
      avatarSources: [],
      kind: 'like',
    })
  const limit = Number(url.searchParams.get('limit') ?? 2)
  const offset = Number(url.searchParams.get('cursor') ?? 0)
  const nextCursor = offset + limit < cards.length ? String(offset + limit) : null
  return send(response, 200, { items: cards.slice(offset, offset + limit), nextCursor })
}

async function changeReaction(request, response, target, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const item =
    target === 'post'
      ? (posts.find((p) => p.id === id) ?? written.get(id))
      : comments.find((c) => c.id === id)
  const key = `${target}:${id}`
  if (request.method === 'PUT') {
    const { kind } = JSON.parse((await readBody(request)) || '{}')
    if (!reactionSet.some((r) => r.code === kind))
      return send(response, 400, {
        status: 400,
        code: 'validation',
        errors: { kind: ['Такой реакции нет в наборе.'] },
      })
    if (!item && target === 'post')
      return send(response, 404, { status: 404, code: 'reactions.post_not_found' })
    if (item?.kind === 'guest')
      return send(response, 403, {
        status: 403,
        code: 'reactions.guest_comment',
        detail: 'На комментарий гостя реакцию не поставить: у его автора нет аккаунта.',
      })
    if (!item || item.authorAccountId === account)
      return send(response, 403, {
        status: 403,
        code: 'reactions.own_content',
        detail: 'На свой пост или комментарий реакцию не ставят.',
      })
    const mine = ownReactions.get(clientOf(request)) ?? new Map()
    ownReactions.set(clientOf(request), mine.set(key, kind))
  } else {
    if (!item && target === 'post')
      return send(response, 404, { status: 404, code: 'reactions.post_not_found' })
    ownReactions.get(clientOf(request))?.delete(key)
  }
  return send(response, 200, reactionState(request, key, account))
}
// Bookmarks (E10-07, ADR-0113): GET /api/v1/posts/{postId}/bookmarks, GET /api/v1/bookmarks/posts?ids=…, PUT and
// DELETE /api/v1/posts/{postId}/bookmark and /api/v1/comments/{id}/bookmark, signed in only. Others keep the first post
// (anna's) four times and the reply «Ответ во второй ветке» (anna's too) twice; the count goes only to the author. The
// signed-in person's bookmarks are kept per client address, as the reactions are.
const othersBookmarks = new Map([
  [`post:${posts[0].id}`, 4],
  [`comment:${comments.find((c) => c.text === 'Ответ во второй ветке').id}`, 2],
])
const ownBookmarks = new Map() // client address -> Set of `post:<id>` and `comment:<id>`, in the order they were put

// The section «Закладки» (E04-12, ADR-0116): every person once kept a post and a comment that are deleted since, so
// their bookmarks start with these two, the oldest; no other route lists them, so the cards and menus never see them.
const goneBookmarks = [
  'post:0195f3a0-0000-7000-8000-00000000dea1',
  'comment:0195f3a0-0000-7000-8000-00000000dea2',
]

function ownBookmarksOf(request) {
  const mine = ownBookmarks.get(clientOf(request)) ?? new Set(goneBookmarks)
  ownBookmarks.set(clientOf(request), mine)
  return mine
}

// GET /api/v1/feeds/bookmarks and /api/v1/comments/bookmarks: the person's own bookmarks of one kind, newest first,
// page by page (the cursor is an offset, as in the other lists here); a deleted target comes without its content.
function bookmarkSection(request, response, url, kind) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const limit = Number(url.searchParams.get('limit') ?? 20)
  const offset = Number(url.searchParams.get('cursor') ?? 0)
  if (!Number.isInteger(limit) || limit < 1 || limit > 100 || !Number.isInteger(offset) || offset < 0)
    return send(response, 400, { status: 400, code: 'validation_failed' })
  const keys = [...ownBookmarksOf(request)].filter((key) => key.startsWith(`${kind}:`)).toReversed()
  const bookmarkedAt = '2026-11-27T10:00:00.000Z'
  const items = keys.slice(offset, offset + limit).map((key) => {
    const id = key.split(':')[1]
    if (kind === 'post') {
      const post = posts.find((p) => p.id === id) ?? written.get(id)
      return {
        postId: id,
        bookmarkedAt,
        card: post?.status === 'published' ? feedItem(post) : null,
      }
    }
    const comment = comments.find((c) => c.id === id && !c.deleted)
    return {
      commentId: id,
      postId: comment?.postId ?? id,
      bookmarkedAt,
      comment: comment ? blogCommentView(comment) : null,
    }
  })
  const next = offset + limit < keys.length ? String(offset + limit) : null
  if (kind === 'post') return send(response, 200, { items, nextCursor: next })
  const shown = items.flatMap((item) => (item.comment ? [item.comment] : []))
  return send(response, 200, { items, nextCursor: next, authors: commentAuthors(request, shown) })
}

function bookmarkState(request, key, account) {
  const [target, id] = key.split(':')
  const item =
    target === 'post'
      ? (posts.find((p) => p.id === id) ?? written.get(id))
      : comments.find((c) => c.id === id)
  const bookmarked = ownBookmarks.get(clientOf(request))?.has(key) ?? false
  const count = (othersBookmarks.get(key) ?? 0) + (bookmarked ? 1 : 0)
  return { bookmarked, count: item?.authorAccountId === account ? count : null }
}

// What the API lists: a target the person keeps, or wrote and someone keeps.
function bookmarkMark(request, key, account) {
  const state = bookmarkState(request, key, account)
  return state.bookmarked || state.count ? { id: key.split(':')[1], ...state } : null
}

function postBookmarks(request, response, postId) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (!posts.some((item) => item.id === postId) && !written.has(postId))
    return send(response, 404, { status: 404, code: 'bookmarks.post_not_found' })
  return send(response, 200, {
    postId,
    post: bookmarkState(request, `post:${postId}`, account),
    comments: comments
      .filter((c) => c.postId === postId)
      .map((c) => bookmarkMark(request, `comment:${c.id}`, account))
      .filter(Boolean),
  })
}

function feedBookmarks(request, response, url) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const ids = url.searchParams.getAll('ids')
  if (ids.length > 100)
    return send(response, 400, {
      status: 400,
      code: 'validation',
      errors: { ids: ['Слишком много постов.'] },
    })
  return send(response, 200, {
    posts: ids.map((id) => bookmarkMark(request, `post:${id}`, account)).filter(Boolean),
  })
}

function changeBookmark(request, response, target, id) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const item =
    target === 'post'
      ? (posts.find((p) => p.id === id) ?? written.get(id))
      : comments.find((c) => c.id === id)
  if (!item) return send(response, 404, { status: 404, code: `bookmarks.${target}_not_found` })
  const key = `${target}:${id}`
  const mine = ownBookmarksOf(request)
  if (request.method === 'PUT') mine.add(key)
  else mine.delete(key)
  return send(response, 200, bookmarkState(request, key, account))
}

/** The `sub` of the bearer token (the fake provider's JWT; the fake does not check the signature). */
function subject(request) {
  try {
    return JSON.parse(Buffer.from(bearer(request).split('.')[1], 'base64url').toString()).sub
  } catch {
    return null
  }
}

// Editing the own profile (E04-03): PUT /api/v1/profiles/me and POST /api/v1/media. Tests run in parallel against
// this one fake, so an edit is kept per client address (`x-forwarded-for`, which the site passes on to the API) and
// only requests from that address see it; the stored blogs never change. The name `сбой` fails as an unavailable API
// would. GET /__uploads?client= lists the files a client uploaded, with whether each one is a JPEG.
const edits = new Map() // client address -> { name, description, avatarId, avatarUrl, avatarSources }
const uploads = [] // { client, id, jpeg, size }
const pixel = Buffer.from('UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==', 'base64')

// The automatic summaries of posts (E17-11, ADR-0271): GET and PUT /api/v1/posts/{id}/summary. Only the long read
// summaryPostId has one, written at once by the fake; every other post has none. The author's switch is kept per client
// address, so the two profiles do not see each other's choice; the reader of the same client sees it at once.
const summarySwitches = new Map() // `${client} ${post}` -> enabled
const summaryTexts = new Map([
  [
    summaryPostId,
    'Автор рассказывает, как за один сезон собрал теплицу: каркас, плёнка и полив, и что пошло не так.',
  ],
])

async function postSummaryRoute(request, response, id) {
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  if (!found) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const own = Boolean(subject(request)) && found.authorAccountId === subject(request)
  const key = `${clientOf(request)} ${id}`
  if (request.method === 'PUT') {
    if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
    if (!own) return send(response, 403, { status: 403, code: 'posts.not_author' })
    const { enabled } = JSON.parse((await readBody(request)) || '{}')
    if (typeof enabled !== 'boolean')
      return send(response, 400, {
        status: 400,
        errors: { enabled: ['Укажите, показывать ли краткое содержание.'] },
      })
    summarySwitches.set(key, enabled)
  }
  const enabled = summarySwitches.get(key) ?? true
  const text = summaryTexts.get(id) ?? null
  const view = (state, shown) => ({
    state,
    text: shown,
    automatic: true,
    enabled: own ? enabled : true,
    manageable: own,
    generatedAt: shown ? '2026-11-20T10:05:00Z' : null,
  })
  if (!text) return send(response, 200, view('none', null))
  if (!enabled) return send(response, 200, own ? view('off', null) : view('none', null))
  return send(response, 200, view('ready', text))
}

// The readings of posts aloud (E17-12, ADR-0272): GET and PUT /api/v1/posts/{id}/audio. Only the long read
// summaryPostId has one, made at once by the fake; every other post has none. The author's switch is kept per client
// address, like the summary's; GET /api/v1/media/{postAudioMedia}/audio gives the fake's file — a second of silence.
const audioSwitches = new Map() // `${client} ${post}` -> enabled
const postAudioMedia = '0195f3a0-0000-7000-8000-0000000000eb'
const postAudios = new Map([[summaryPostId, postAudioMedia]])

function silentWav() {
  const samples = 8000
  const wav = Buffer.alloc(44 + samples, 0x80)
  wav.write('RIFF', 0, 'latin1')
  wav.writeInt32LE(wav.length - 8, 4)
  wav.write('WAVEfmt ', 8, 'latin1')
  wav.writeInt32LE(16, 16)
  wav.writeInt16LE(1, 20)
  wav.writeInt16LE(1, 22)
  wav.writeInt32LE(samples, 24)
  wav.writeInt32LE(samples, 28)
  wav.writeInt16LE(1, 32)
  wav.writeInt16LE(8, 34)
  wav.write('data', 36, 'latin1')
  wav.writeInt32LE(samples, 40)
  return wav
}

async function postAudioRoute(request, response, id) {
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  if (!found) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  const own = Boolean(subject(request)) && found.authorAccountId === subject(request)
  const key = `${clientOf(request)} ${id}`
  if (request.method === 'PUT') {
    if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
    if (!own) return send(response, 403, { status: 403, code: 'posts.not_author' })
    const { enabled } = JSON.parse((await readBody(request)) || '{}')
    if (typeof enabled !== 'boolean')
      return send(response, 400, { status: 400, errors: { enabled: ['Укажите, озвучивать ли пост.'] } })
    audioSwitches.set(key, enabled)
  }
  const enabled = audioSwitches.get(key) ?? true
  const media = postAudios.get(id) ?? null
  const view = (state, url) => ({
    state,
    url,
    automatic: true,
    enabled: own ? enabled : true,
    manageable: own,
    generatedAt: url ? '2026-11-20T10:06:00Z' : null,
  })
  if (!media) return send(response, 200, view('none', null))
  if (!enabled) return send(response, 200, own ? view('off', null) : view('none', null))
  return send(response, 200, view('ready', `/api/v1/media/${media}/audio`))
}

function postAudioFile(response) {
  response.writeHead(200, { ...cors, 'content-type': 'audio/wav', 'accept-ranges': 'none' })
  return response.end(silentWav())
}

// The announcements of the author's posts in their channels (E19-19, ADR-0257), kept per client address with the
// channels: GET and POST /api/v1/posts/{id}/telegram-announcement. The fake gateway publishes at once: an announcement
// asked for is «sending» in the answer and «sent» at the next look, as message 100000 of the channel.
function telegramAnnouncementRoute(request, response, id) {
  const found = posts.find((item) => item.id === id) ?? written.get(id)
  if (!found) return send(response, 404, { status: 404, code: 'posts.post_not_found' })
  if (found.authorAccountId !== subject(request))
    return send(response, 403, { status: 403, code: 'forbidden' })
  const blog = telegramOf(clientOf(request))
  blog.announced ??= new Map() // `${post} ${channel}` -> status
  const key = (channel) => `${id} ${channel.channel}`
  const announcing = blog.channels.filter((c) => c.announcements)
  const view = (fresh) => ({
    announceable: found.status === 'published' && found.origin !== 'telegram' && !found.repostOfPostId,
    channels: announcing.map((c) => {
      const status = fresh.has(key(c)) ? 'sending' : (blog.announced.get(key(c)) ?? 'ready')
      return {
        channel: c.channel,
        url: c.url,
        status,
        failure: null,
        messageUrl: status === 'sent' && c.url ? `${c.url}/100000` : null,
        sentAt: status === 'sent' ? new Date().toISOString() : null,
      }
    }),
  })
  if (request.method === 'GET') return send(response, 200, view(new Set()))
  const shown = view(new Set())
  if (!shown.announceable) return send(response, 409, { status: 409, code: 'post_not_announceable' })
  const asked = announcing.filter((c) => !blog.announced.has(key(c))).map(key)
  if (asked.length === 0) return send(response, 409, { status: 409, code: 'nothing_to_announce' })
  for (const one of asked) blog.announced.set(one, 'sent')
  return send(response, 202, view(new Set(asked)))
}

function clientOf(request) {
  return String(request.headers['x-forwarded-for'] ?? '')
}

function edited(blog, request) {
  const edit = clientOf(request) && edits.get(clientOf(request))
  const empty = { avatarId: null, avatarUrl: null, avatarSources: [], cover: null }
  const shown = { ...empty, ...blog, ...subscriptionFields(blog, request) }
  const own = blog.owner === owner && blog.type === 'personal'
  const withOnboarding = own
    ? { ...shown, onboardingPending: onboarding.get(clientOf(request)) === 'pending' }
    : shown
  // A topic shows what its owner changed on its management page (E11-12).
  const topic = blog.type === 'topic' && topicStateOf(request, blog)
  if (topic)
    return {
      ...withOnboarding,
      description: topic.description,
      rules: topic.rules,
      cover: topic.cover,
      owner: topic.owner,
    }
  return edit && blog.owner === owner ? { ...withOnboarding, ...edit } : withOnboarding
}

// The onboarding (E03-10, ADR-0102): POST /__newcomer?client= makes the person of that client address a new account —
// an empty name and the onboarding ahead — so only that client is led through it after sign-in. POST
// /api/v1/profiles/me/onboarding saves the name, the avatar and the topics as the edits and subscriptions do, once; a
// second answer is 409 like the API's. The name сбой fails as an unavailable API would.
const onboarding = new Map() // client address -> 'pending' | 'done'

async function finishOnboarding(request, response) {
  const reader = subject(request)
  const own = blogs.find((blog) => reader && blog.owner === reader)
  if (!own) return send(response, 401, { status: 401, code: 'unauthorized' })
  const client = clientOf(request)
  const input = JSON.parse((await readBody(request)) || '{}')
  if (input.name?.trim() === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  if (onboarding.get(client) !== 'pending')
    return send(response, 409, { status: 409, code: 'blogs.onboarding_done' })
  const errors = {}
  const name = clean(input.name)
  if (name && (length(name) < 2 || length(name) > 25)) errors.name = ['Имя — от 2 до 25 символов.']
  if (input.avatarId && !uploads.some((file) => file.id === input.avatarId))
    errors.avatarId = ['Такого загруженного файла нет.']
  const topicIds = input.topicIds ?? []
  if (topicIds.some((id) => !blogs.some((blog) => blog.id === id && blog.type === 'topic')))
    errors.topicIds = ['Такой темы нет.']
  if (Object.keys(errors).length > 0)
    return send(response, 400, { status: 400, code: 'validation_failed', errors })
  const edit = edits.get(client) ?? {}
  edits.set(client, {
    ...edit,
    ...(name ? { name } : {}),
    ...(input.avatarId
      ? {
          avatarId: input.avatarId,
          avatarUrl: `http://127.0.0.1:${port}/__images/${input.avatarId}-128.webp`,
          avatarSources: [64, 128, 192].map((width) => ({
            url: `http://127.0.0.1:${port}/__images/${input.avatarId}-${width}.webp`,
            width,
          })),
        }
      : {}),
  })
  const followed = subscribedBy(request)
  for (const id of topicIds) followed.add(id)
  onboarding.set(client, 'done')
  return send(response, 200, { ...edited(own, request), owner: undefined })
}

// Subscriptions (E11-03, ADR-0085): PUT and DELETE /api/v1/blogs/{id}/subscription. Like the edits, they are kept per
// client address, so only that client sees them. «Книги» has 41 subscribers of others, the other blogs none; anna
// follows no one of her own. Her own blog is refused, and the subscription to «Сбой» fails as an unavailable API would.
const othersSubscribers = { books: 41 }
const subscriptions = new Map() // client address -> Set of blog ids

function subscribedBy(request) {
  const client = clientOf(request)
  if (client && !subscriptions.has(client)) subscriptions.set(client, new Set())
  return subscriptions.get(client) ?? new Set()
}

// The bells (E11-04, ADR-0118): the blogs a client turned the notifications about new posts on for.
const bells = new Map()

function bellsOf(request) {
  const client = clientOf(request)
  if (client && !bells.has(client)) bells.set(client, new Set())
  return bells.get(client) ?? new Set()
}

function subscriptionFields(blog, request) {
  const reader = subject(request)
  const own = reader ? subscribedBy(request) : new Set()
  const subscribed = own.has(blog.id)
  return {
    subscriberCount: (othersSubscribers[blog.nickname] ?? 0) + (subscribed ? 1 : 0),
    subscriptionCount: blog.type === 'personal' ? (reader && blog.owner === reader ? own.size : 0) : null,
    subscribed,
    notifyNewPosts: subscribed && bellsOf(request).has(blog.id),
  }
}

function changeBell(request, response, blogId) {
  const reader = subject(request)
  if (!reader) return send(response, 401, { status: 401, code: 'unauthorized' })
  const blog = blogs.find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'blogs.blog_not_found' })
  if (blog.nickname === 'bell-outage') return send(response, 500, { status: 500, code: 'internal' })
  if (!subscribedBy(request).has(blog.id))
    return send(response, 409, {
      status: 409,
      code: 'blogs.not_subscribed',
      detail: 'Уведомления о постах включаются только у подписки.',
    })
  if (request.method === 'PUT') bellsOf(request).add(blog.id)
  else bellsOf(request).delete(blog.id)
  const { subscriberCount, subscribed, notifyNewPosts } = subscriptionFields(blog, request)
  return send(response, 200, { subscriberCount, subscribed, notifyNewPosts })
}

function changeSubscription(request, response, blogId) {
  const reader = subject(request)
  if (!reader) return send(response, 401, { status: 401, code: 'unauthorized' })
  const blog = blogs.find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'blogs.blog_not_found' })
  if (blog.nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  if (blog.type === 'personal' && blog.owner === reader)
    return send(response, 403, {
      status: 403,
      code: 'blogs.own_blog',
      detail: 'На свой блог подписаться нельзя.',
    })
  const own = subscribedBy(request)
  if (request.method === 'PUT') own.add(blog.id)
  else {
    own.delete(blog.id)
    bellsOf(request).delete(blog.id)
  }
  const { subscriberCount, subscribed, notifyNewPosts } = subscriptionFields(blog, request)
  return send(response, 200, { subscriberCount, subscribed, notifyNewPosts })
}

// The lists behind the numbers (E04-06, ADR-0099): GET /api/v1/blogs/{id}/subscribers and …/subscriptions, page by
// page with a cursor (here the offset), exactly as many rows as subscriptionFields counts. The 41 others of «Книги» are
// readers «Читатель 1…41»; the person's own subscription comes first, as the newest. Only the person's own blog lists
// its subscriptions (the others follow no one here). The subscribers of «Сбой» fail as an unavailable API would.
function listCard(blog, request, reader) {
  return {
    id: blog.id,
    type: blog.type,
    name: blog.name,
    nickname: blog.nickname,
    avatarSources: [],
    subscribed: Boolean(reader) && subscribedBy(request).has(blog.id),
    own: Boolean(reader) && blog.type === 'personal' && blog.owner === reader,
  }
}

function sendListPage(response, url, cards) {
  const limit = Number(url.searchParams.get('limit') ?? 20)
  const offset = Number(url.searchParams.get('cursor') ?? 0)
  const items = cards.slice(offset, offset + limit)
  const nextCursor = offset + limit < cards.length ? String(offset + limit) : null
  return send(response, 200, { items, nextCursor })
}

function subscriberList(request, response, url, blogId) {
  const blog = blogs.find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'blogs.blog_not_found' })
  if (blog.nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  const reader = subject(request)
  const cards = []
  const mine = reader && blogs.find((item) => item.type === 'personal' && item.owner === reader)
  if (mine && subscribedBy(request).has(blog.id)) cards.push(listCard(mine, request, reader))
  for (let i = 1; i <= (othersSubscribers[blog.nickname] ?? 0); i++) {
    const id = `0195f3a0-0000-7000-8000-${String(900000000000 + i)}`
    cards.push({
      id,
      type: 'personal',
      name: `Читатель ${i}`,
      nickname: `reader${i}`,
      avatarSources: [],
      subscribed: false,
      own: false,
    })
  }
  return sendListPage(response, url, cards)
}

function subscriptionList(request, response, url, blogId) {
  const blog = blogs.find((item) => item.id === blogId)
  if (!blog) return send(response, 404, { status: 404, code: 'blogs.blog_not_found' })
  if (blog.type !== 'personal')
    return send(response, 404, { status: 404, code: 'blogs.topic_has_no_subscriptions' })
  const reader = subject(request)
  const followed = reader && blog.owner === reader ? [...subscribedBy(request)].reverse() : []
  const cards = followed
    .map((id) => blogs.find((item) => item.id === id))
    .filter(Boolean)
    .map((item) => listCard(item, request, reader))
  return sendListPage(response, url, cards)
}

// The section «Подписки» (E11-05, ADR-0130): GET /api/v1/subscriptions lists the client's own subscriptions, the newest
// first, searched by name or nickname (`q`) and narrowed by `type`; POST /api/v1/subscriptions/unsubscribe drops the
// given ones at once, only the client's own, and says how many went. The real rules are tested by the backend
// (OwnSubscriptionApiTests).
function ownSubscriptionList(request, response, url) {
  const reader = subject(request)
  if (!reader) return send(response, 401, { status: 401, code: 'unauthorized' })
  const q = (url.searchParams.get('q') ?? '').trim().toLowerCase()
  const type = url.searchParams.get('type') ?? 'all'
  const cards = [...subscribedBy(request)]
    .reverse()
    .map((id) => blogs.find((item) => item.id === id))
    .filter(Boolean)
    .filter((blog) => type === 'all' || blog.type === type)
    .filter((blog) => !q || [blog.name, blog.nickname].some((text) => (text ?? '').toLowerCase().includes(q)))
    .map((blog) => listCard(blog, request, reader))
  return sendListPage(response, url, cards)
}

// GET /api/v1/subscriptions/marks?ids=… (E11-03a, ADR-0227): the state of «Подписаться» on the cards of a feed.
function subscriptionMarks(request, response, url) {
  const reader = subject(request)
  if (!reader) return send(response, 401, { status: 401, code: 'unauthorized' })
  const asked = new Set(url.searchParams.getAll('ids'))
  if (asked.size > 100)
    return send(response, 400, { status: 400, code: 'validation', errors: { ids: ['Не больше 100.'] } })
  return send(response, 200, {
    blogs: blogs
      .filter((blog) => asked.has(blog.id))
      .map((blog) => ({
        id: blog.id,
        subscribed: subscribedBy(request).has(blog.id),
        canSubscribe: !(blog.type === 'personal' && blog.owner === reader),
      })),
  })
}

async function unsubscribeFromMany(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const { blogIds } = JSON.parse((await readBody(request)) || '{}')
  if (!Array.isArray(blogIds) || blogIds.length === 0 || blogIds.length > 100)
    return send(response, 400, { status: 400, code: 'validation', errors: { blogIds: ['1–100'] } })
  const own = subscribedBy(request)
  let unsubscribed = 0
  for (const id of new Set(blogIds)) {
    if (own.delete(id)) unsubscribed++
    bellsOf(request).delete(id)
  }
  return send(response, 200, { unsubscribed })
}

function readBytes(request) {
  return new Promise((resolve) => {
    const chunks = []
    request.on('data', (chunk) => chunks.push(chunk))
    request.on('end', () => resolve(Buffer.concat(chunks)))
  })
}

const graphemes = new Intl.Segmenter('ru', { granularity: 'grapheme' })
const length = (text) => [...graphemes.segment((text ?? '').trim())].length
const clean = (text) => (text ?? '').trim() || null

async function editProfile(request, response) {
  const reader = subject(request)
  const own = blogs.find((blog) => reader && blog.owner === reader)
  if (!own) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  if (input.name?.trim() === 'сбой') return send(response, 500, { status: 500, code: 'internal' })
  const errors = {}
  if (length(input.name) > 25) errors.name = ['Название — не длиннее 25 символов.']
  if (length(input.description) > 160) errors.description = ['Описание — не длиннее 160 символов.']
  if (input.avatarId && !uploads.some((file) => file.id === input.avatarId))
    errors.avatarId = ['Такого загруженного файла нет.']
  if (Object.keys(errors).length > 0)
    return send(response, 400, { status: 400, code: 'validation_failed', errors })
  edits.set(clientOf(request), {
    ...edits.get(clientOf(request)),
    name: clean(input.name),
    description: clean(input.description),
    avatarId: input.avatarId ?? null,
    // The delivery link (ADR-0037): here the fake itself stands in for imgproxy.
    avatarUrl: input.avatarId ? `http://127.0.0.1:${port}/__images/${input.avatarId}-128.webp` : null,
    // One square per screen density (ADR-0040), as the API gives them.
    avatarSources: input.avatarId
      ? [64, 128, 192].map((width) => ({
          url: `http://127.0.0.1:${port}/__images/${input.avatarId}-${width}.webp`,
          width,
        }))
      : [],
  })
  // The owner's own view: `owner` is the fake's, not the API's (undefined drops it from the JSON).
  return send(response, 200, { ...edited(own, request), owner: undefined })
}

// The nickname (E04-05, ADR-0090): PUT /api/v1/profiles/me/nickname, kept per client address like the edits. A
// nickname of another blog or topic and `settings` are refused, `outage` fails as an unavailable API would; the second
// change of one client is too soon (30 days). The old nickname keeps answering with the blog, so the site redirects.
function nicknameRefusal(nickname, own) {
  if (nickname === 'settings') return 'Такой никнейм выбрать нельзя.'
  if ([...blogs, ...createdTopics].some((blog) => blog.nickname === nickname && blog.id !== own.id))
    return 'Этот никнейм уже занят блогом или темой.'
  return null
}

// The check as the person types (#415): GET /api/v1/profiles/me/nickname/check?nickname=, by the same rules.
function checkNickname(request, response, url) {
  const reader = subject(request)
  const own = blogs.find((blog) => reader && blog.owner === reader)
  if (!own) return send(response, 401, { status: 401, code: 'unauthorized' })
  const nickname = (url.searchParams.get('nickname') ?? '').replace(/^@/, '').toLowerCase()
  if (nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  const message = nicknameRefusal(nickname, own)
  return send(response, 200, { available: message === null, message })
}

async function changeNickname(request, response) {
  const reader = subject(request)
  const own = blogs.find((blog) => reader && blog.owner === reader)
  if (!own) return send(response, 401, { status: 401, code: 'unauthorized' })
  const nickname = String(JSON.parse((await readBody(request)) || '{}').nickname ?? '')
    .replace(/^@/, '')
    .toLowerCase()
  if (nickname === 'outage') return send(response, 500, { status: 500, code: 'internal' })
  const refusal = nicknameRefusal(nickname, own)
  if (refusal)
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { nickname: [refusal] } })
  const edit = edits.get(clientOf(request)) ?? {}
  if (edit.nicknameChangeableFrom)
    return send(response, 409, {
      status: 409,
      code: 'blogs.nickname_change_too_soon',
      detail: 'Никнейм можно менять раз в 30 дней; следующая смена — с 2027-01-01.',
    })
  edits.set(clientOf(request), { ...edit, nickname, nicknameChangeableFrom: '2099-01-01T00:00:00Z' })
  return send(response, 200, { ...edited(own, request), owner: undefined })
}

// The cover (E04-04, ADR-0079): PUT and DELETE /api/v1/profiles/me/cover, kept per client address like the edits.
// The sources are the fake's square pixel, so the picture is taller than the header and can be moved.
async function setCover(request, response) {
  const reader = subject(request)
  const own = blogs.find((blog) => reader && blog.owner === reader)
  if (!own) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = request.method === 'PUT' ? JSON.parse((await readBody(request)) || '{}') : null
  if (input) {
    const errors = {}
    if (!uploads.some((file) => file.id === input.mediaId))
      errors.mediaId = ['Такого загруженного файла нет.']
    const position = input.position ?? 50
    if (!Number.isInteger(position) || position < 0 || position > 100)
      errors.position = ['Положение обложки — от 0 до 100.']
    if (Object.keys(errors).length > 0)
      return send(response, 400, { status: 400, code: 'validation_failed', errors })
  }
  const cover = input
    ? {
        id: input.mediaId,
        position: input.position ?? 50,
        sources: [400, 640, 800, 1280, 1920].map((width) => ({
          url: `http://127.0.0.1:${port}/__images/${input.mediaId}-cover-${width}.webp`,
          width,
        })),
        preview: { color: '#336699', image: `data:image/webp;base64,${pixel.toString('base64')}` },
      }
    : null
  edits.set(clientOf(request), { ...edits.get(clientOf(request)), cover })
  return send(response, 200, { ...edited(own, request), owner: undefined })
}

// The management of a topic (E11-12, ADR-0121): GET /api/v1/topics/{id}/management, PUT …/settings, PUT and DELETE
// …/cover, POST …/moderators, DELETE …/moderators/{accountId}, PUT and DELETE …/transfer, POST …/transfer/accept.
// Kept per client address and topic; a person is named by the nickname of a stored personal blog. «Книги» of Борис
// starts offered to the fake provider's account, so a signed-in test accepts or declines it. The real rules are the
// backend's (TopicManagementApiTests).
const topicStates = new Map() // `${client} ${topicId}` -> { description, rules, cover, owner, moderators, transfer }

function topicStateOf(request, topic) {
  const key = `${clientOf(request)} ${topic.id}`
  if (!topicStates.has(key))
    topicStates.set(key, {
      description: topic.description ?? null,
      rules: topic.rules ?? null,
      cover: null,
      owner: topic.owner,
      moderators: [],
      transfer: topic.nickname === 'books' ? { to: owner, offeredAt: '2026-11-28T10:00:00Z' } : null,
    })
  return topicStates.get(key)
}

function topicMember(accountId) {
  const blog = blogs.find((item) => item.type === 'personal' && item.owner === accountId)
  return blog
    ? { accountId, blogId: blog.id, name: blog.name, nickname: blog.nickname }
    : { accountId, blogId: null, name: null, nickname: null }
}

function managementView(topic, state, reader) {
  const role =
    reader && reader === state.owner ? 'owner' : state.moderators.includes(reader) ? 'moderator' : 'none'
  const toYou = Boolean(reader) && state.transfer?.to === reader
  return {
    id: topic.id,
    name: topic.name,
    nickname: topic.nickname,
    description: state.description,
    rules: state.rules,
    role,
    owner: state.owner ? topicMember(state.owner) : null,
    moderators: state.moderators.map(topicMember),
    transfer:
      state.transfer && (role === 'owner' || toYou)
        ? { to: topicMember(state.transfer.to), offeredAt: state.transfer.offeredAt }
        : null,
    transferToYou: toYou,
  }
}

const invalid = (errors) => ({ status: 400, code: 'validation_failed', errors })

function personByNickname(nickname) {
  const value = String(nickname ?? '')
    .trim()
    .replace(/^@/, '')
    .toLowerCase()
  return blogs.find((blog) => blog.type === 'personal' && blog.nickname && blog.nickname === value)?.owner
}

async function manageTopic(request, response, topicId, path) {
  const topic = [...blogs, ...createdTopics].find((blog) => blog.type === 'topic' && blog.id === topicId)
  if (!topic) return send(response, 404, { status: 404, code: 'blogs.topic_not_found' })
  const reader = subject(request)
  const state = topicStateOf(request, topic)
  const view = () => send(response, 200, managementView(topic, state, reader))
  if (path === '/management' && request.method === 'GET') return view()
  if (!reader) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = ['PUT', 'POST'].includes(request.method) ? JSON.parse((await readBody(request)) || '{}') : {}
  const offered = state.transfer?.to === reader
  if (path === '/transfer' && request.method === 'DELETE' && offered) {
    state.transfer = null
    return view()
  }
  if (path === '/transfer/accept' && request.method === 'POST') {
    if (!offered)
      return send(response, 403, {
        status: 403,
        code: 'blogs.no_transfer_offer',
        detail: 'Эту тему вам не предлагали.',
      })
    state.owner = reader
    state.transfer = null
    state.moderators = state.moderators.filter((id) => id !== reader)
    return view()
  }
  if (state.owner !== reader)
    return send(response, 403, {
      status: 403,
      code: 'blogs.not_topic_owner',
      detail: 'Управлять темой может только её владелец.',
    })
  if (path === '/settings' && request.method === 'PUT') {
    const errors = {}
    if (length(clean(input.description)) > 160) errors.description = ['Описание — не длиннее 160 символов.']
    if (length(clean(input.rules)) > 2000) errors.rules = ['Правила — не длиннее 2000 символов.']
    if (Object.keys(errors).length > 0) return send(response, 400, invalid(errors))
    state.description = clean(input.description)
    state.rules = clean(input.rules)
    return view()
  }
  if (path === '/moderators' && request.method === 'POST') {
    const person = personByNickname(input.nickname)
    const problem = !person
      ? 'Нет блога с таким никнеймом.'
      : person === reader
        ? 'Владелец темы не может быть её модератором.'
        : state.moderators.includes(person)
          ? 'Этот человек уже модератор темы.'
          : null
    if (problem) return send(response, 400, invalid({ nickname: [problem] }))
    state.moderators.push(person)
    return view()
  }
  const [, removed] = path.match(/^\/moderators\/([^/]+)$/) ?? []
  if (removed && request.method === 'DELETE') {
    state.moderators = state.moderators.filter((id) => id !== removed)
    return view()
  }
  if (path === '/transfer' && request.method === 'PUT') {
    const person = personByNickname(input.nickname)
    const problem = !person
      ? 'Нет блога с таким никнеймом.'
      : person === reader
        ? 'Тема уже ваша: выберите другого человека.'
        : null
    if (problem) return send(response, 400, invalid({ nickname: [problem] }))
    if (state.transfer?.to !== person) state.transfer = { to: person, offeredAt: new Date().toISOString() }
    return view()
  }
  if (path === '/transfer' && request.method === 'DELETE') {
    state.transfer = null
    return view()
  }
  if (path === '/cover' && ['PUT', 'DELETE'].includes(request.method)) {
    if (request.method === 'PUT') {
      if (!uploads.some((file) => file.id === input.mediaId))
        return send(response, 400, invalid({ mediaId: ['Такого загруженного файла нет.'] }))
      state.cover = {
        id: input.mediaId,
        position: input.position ?? 50,
        sources: [400, 640, 800, 1280, 1920].map((width) => ({
          url: `http://127.0.0.1:${port}/__images/${input.mediaId}-cover-${width}.webp`,
          width,
        })),
        preview: { color: '#336699', image: `data:image/webp;base64,${pixel.toString('base64')}` },
      }
    } else state.cover = null
    return send(response, 200, {
      ...edited(topic, request),
      registeredAt: null,
      owner: null,
      accountId: null,
      blocked: false,
    })
  }
  return send(response, 404, { status: 404, code: 'not_found' })
}

// The account's settings (E04-08, ADR-0070): GET /api/v1/preferences/me and PUT /api/v1/preferences/me/general.
// Kept per client address, as the profile edits are: two browsers of one test sending the same `x-forwarded-for` are
// two devices of the same person.
// «Основные» of an account of its own (`x-fake-account`) are kept per account: a request the browser sends while it
// leaves a page comes without the test's `x-forwarded-for`, and the site's server would remember the defaults.
const preferences = new Map() // account or client address -> { theme, readingFont, readingSize }
const generalKey = (request) => (subject(request) === owner ? clientOf(request) : subject(request))
const generalDefaults = { theme: 'system', readingFont: 'sans', readingSize: 'medium' }
// client address -> { freshMinRating, homeFeed, autoplayVideo, hideViewed } (E08-07, E08-13, PUT …/preferences/me/feeds)
// and myFeedSort (E08-04a, PUT …/preferences/me/feeds/my)
const feedPreferences = new Map()
const feedDefaults = {
  freshMinRating: null,
  homeFeed: 'popular',
  autoplayVideo: true,
  hideViewed: false,
  myFeedSort: 'date',
}
const homeFeeds = ['popular', 'fresh', 'my']
// client address -> who may write (E13-08, ADR-0204, PUT /api/v1/preferences/me/messages)
const messagePreferences = new Map()
const incomingChoices = ['everyone', 'subscriptions', 'nobody']
const generalChoices = {
  theme: ['system', 'light', 'dark'],
  readingFont: ['sans', 'serif'],
  readingSize: ['small', 'medium', 'large', 'xlarge'],
}

function preferencesOf(request) {
  return {
    general: preferences.get(generalKey(request)) ?? generalDefaults,
    feeds: feedPreferences.get(clientOf(request)) ?? feedDefaults,
    messages: { incoming: messagePreferences.get(clientOf(request)) ?? 'everyone' },
  }
}

async function saveMessagePreferences(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  if (!incomingChoices.includes(input.incoming))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { incoming: ['invalid'] } })
  messagePreferences.set(clientOf(request), input.incoming)
  return send(response, 200, preferencesOf(request))
}

function ownPreferences(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  return send(response, 200, preferencesOf(request))
}

async function saveFeeds(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  const rating = input.freshMinRating ?? null
  if (rating !== null && !freshThresholds.includes(String(rating)))
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: { freshMinRating: ['invalid'] },
    })
  if (input.homeFeed != null && !homeFeeds.includes(input.homeFeed))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { homeFeed: ['invalid'] } })
  // The home feed and the autoplay keep their saved values when left out (ADR-0110).
  const saved = feedPreferences.get(clientOf(request)) ?? feedDefaults
  feedPreferences.set(clientOf(request), {
    ...saved,
    freshMinRating: rating,
    homeFeed: input.homeFeed ?? saved.homeFeed,
    autoplayVideo: typeof input.autoplayVideo === 'boolean' ? input.autoplayVideo : saved.autoplayVideo,
    hideViewed: typeof input.hideViewed === 'boolean' ? input.hideViewed : saved.hideViewed,
  })
  return send(response, 200, preferencesOf(request))
}

async function saveMyFeedSort(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const { sort } = JSON.parse((await readBody(request)) || '{}')
  if (!myFeedSorts.includes(sort))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { sort: ['invalid'] } })
  const saved = feedPreferences.get(clientOf(request)) ?? feedDefaults
  feedPreferences.set(clientOf(request), { ...saved, myFeedSort: sort })
  return send(response, 200, preferencesOf(request))
}

// «Кто может комментировать по умолчанию» of the own blog (E09-14, ADR-0166): GET and PUT /api/v1/profiles/me/comments,
// kept per client address; a new post without its own choice takes it.
const commentDefaults = new Map() // client address -> 'everyone' | 'subscribers' | 'nobody'
const commentDefaultOf = (request) => commentDefaults.get(clientOf(request)) ?? 'everyone'

async function commentDefaultRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (request.method === 'PUT') {
    const input = JSON.parse((await readBody(request)) || '{}')
    if (!['everyone', 'subscribers', 'nobody'].includes(input.comments))
      return send(response, 400, { status: 400, code: 'validation_failed', errors: { comments: ['?'] } })
    commentDefaults.set(clientOf(request), input.comments)
  }
  return send(response, 200, { comments: commentDefaultOf(request) })
}

// Whether search engines may index the own blog (ADR-0228): GET and PUT /api/v1/profiles/me/indexing, kept per client
// address; the blog then says so to every reader of the same address.
const closedBlogs = new Map() // client address -> boolean
const blogClosed = (request) => closedBlogs.get(clientOf(request)) ?? false

async function blogIndexingRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (request.method === 'PUT')
    closedBlogs.set(clientOf(request), JSON.parse((await readBody(request)) || '{}').noIndex === true)
  return send(response, 200, { noIndex: blogClosed(request) })
}

// The Telegram channels of the own blog (E19-20, ADR-0238, ADR-0241), kept per client address: GET
// /api/v1/profiles/me/channels, POST and DELETE …/request, POST …/confirm, DELETE …/{channel}, GET and POST
// …/{channel}/import. The fake gateway is driven by the test: POST /__telegram/seen?client= {channel, title, url} is the
// bot seeing the code in a channel; channel -1009 is linked to another blog (409 channel_taken). An import moves on by a
// quarter at every look; a channel posted with `unavailable: true` stops as the real gateway does until history can be
// read (stopReason unavailable). The choices of the body (since, copyMedia, includeReposts, #660; importComments,
// #677) are kept on a new import; a stopped one goes on with its own. An import that takes the comments of a channel
// with guest comments switched on ends with commentsFailure unavailable, as with the real gateway (ADR-0255).
const telegramBlogs = new Map() // client address -> { channels, request, imports, unavailable }
const telegramOf = (client) => {
  if (!telegramBlogs.has(client))
    telegramBlogs.set(client, { channels: [], request: null, imports: new Map(), unavailable: new Set() })
  return telegramBlogs.get(client)
}

function telegramImportStep(blog, channel) {
  const run = blog.imports.get(channel)
  if (!run || run.status !== 'running') return run
  if (blog.unavailable.has(channel))
    return Object.assign(run, { status: 'stopped', stopReason: 'unavailable', progress: null })
  run.progress = Math.min(100, run.progress + 25)
  run.imported = Math.round((run.progress / 100) * 12)
  if (run.progress >= 50) run.skipped = 1
  if (run.progress === 100)
    Object.assign(run, {
      status: 'finished',
      skipped: 2,
      failed: 1,
      finishedAt: new Date().toISOString(),
      commentsFailure:
        run.importComments && blog.channels.find((c) => c.channel === channel)?.guestComments
          ? 'unavailable'
          : null,
      problems: [
        { message: 40, outcome: 'failed', reason: 'invalid', url: `https://t.me/c/${channel.slice(4)}/40` },
        { message: 12, outcome: 'skipped', reason: 'repost', url: `https://t.me/c/${channel.slice(4)}/12` },
        { message: 3, outcome: 'skipped', reason: 'link_code', url: null },
      ],
    })
  return run
}

async function telegramChannelsRoute(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const blog = telegramOf(clientOf(request))
  const path = url.pathname.slice('/api/v1/profiles/me/channels'.length)
  if (path === '' && request.method === 'GET')
    return send(response, 200, { channels: blog.channels, request: blog.request })
  if (path === '/request' && request.method === 'POST') {
    const part = () => randomBytes(4).toString('hex').toUpperCase().slice(0, 4)
    blog.request = {
      code: `${part()}-${part()}-${part()}`,
      expiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      seen: null,
    }
    return send(response, 200, blog.request)
  }
  if (path === '/request' && request.method === 'DELETE') {
    blog.request = null
    return send(response, 204)
  }
  if (path === '/confirm' && request.method === 'POST') {
    const seen = blog.request?.seen
    if (!seen) return send(response, 409, { status: 409, code: 'channel_code_not_seen' })
    if (seen.channel === '-1009') return send(response, 409, { status: 409, code: 'channel_taken' })
    const linked = {
      channel: seen.channel,
      url: seen.url,
      linkedAt: new Date().toISOString(),
      relay: 'confirm',
      originalLink: true,
      guestComments: false,
      topicId: null,
      filter: { hashtag: null, kinds: ['text', 'photo', 'video', 'poll', 'file'], minLength: 0 },
      announcements: false,
    }
    blog.channels = [...blog.channels.filter((c) => c.channel !== seen.channel), linked]
    blog.request = null
    return send(response, 200, linked)
  }
  // The link to the original on the channel's posts (E19-12, ADR-0244): PUT …/{channel}/original-link.
  const [, linkOf] = /^\/(-?\d+)\/original-link$/.exec(path) ?? []
  if (linkOf && request.method === 'PUT') {
    const found = blog.channels.find((c) => c.channel === linkOf)
    if (!found) return send(response, 404, { status: 404, code: 'not_found' })
    const { shown } = JSON.parse((await readBody(request)) || '{}')
    if (typeof shown !== 'boolean')
      return send(response, 400, { status: 400, errors: { shown: ['true или false'] } })
    found.originalLink = shown
    return send(response, 200, found)
  }
  // The rest of the channel's settings (E19-16, ADR-0249): PUT …/{channel}/relay, guest-comments, topic, filter, and
  // announcements (E19-19, ADR-0257).
  const [, settingOf, setting] =
    /^\/(-?\d+)\/(relay|guest-comments|topic|filter|announcements)$/.exec(path) ?? []
  if (settingOf && request.method === 'PUT') {
    const found = blog.channels.find((c) => c.channel === settingOf)
    if (!found) return send(response, 404, { status: 404, code: 'not_found' })
    const body = JSON.parse((await readBody(request)) || '{}')
    const invalid = (field) =>
      send(response, 400, { status: 400, errors: { [field]: ['Неверное значение.'] } })
    if (setting === 'relay') {
      if (!['confirm', 'auto', 'off'].includes(body.relay)) return invalid('relay')
      found.relay = body.relay
    } else if (setting === 'guest-comments') {
      if (typeof body.taken !== 'boolean') return invalid('taken')
      found.guestComments = body.taken
    } else if (setting === 'announcements') {
      if (typeof body.announced !== 'boolean') return invalid('announced')
      found.announcements = body.announced
    } else if (setting === 'topic') {
      if (body.topicId !== null && !topics().some((t) => t.id === body.topicId)) return invalid('topicId')
      found.topicId = body.topicId
    } else {
      const kinds = ['text', 'photo', 'video', 'poll', 'file'].filter((k) => body.kinds?.includes(k))
      const hashtag = String(body.hashtag ?? '')
        .trim()
        .replace(/^#/, '')
        .toLowerCase()
      if (kinds.length === 0) return invalid('kinds')
      if (!/^[\p{L}\p{N}_]*$/u.test(hashtag)) return invalid('hashtag')
      found.filter = { hashtag: hashtag || null, kinds, minLength: body.minLength }
    }
    return send(response, 200, found)
  }
  // The export of a channel (E19-08): a file named «other.zip» is another channel's (422 archive_wrong_channel).
  const [, archived] = /^\/(-?\d+)\/import\/archive$/.exec(path) ?? []
  if (archived && request.method === 'POST') {
    if (!blog.channels.some((c) => c.channel === archived))
      return send(response, 404, { status: 404, code: 'channel_not_linked' })
    const form = await readBody(request)
    if (form.includes('filename="other.zip"'))
      return send(response, 422, { status: 422, code: 'archive_wrong_channel' })
    blog.unavailable.delete(archived)
    blog.imports.set(archived, {
      id: randomUUID(),
      channel: archived,
      status: 'running',
      source: 'archive',
      stopReason: null,
      since: null,
      copyMedia: true,
      includeReposts: false,
      importComments: !/name="importComments"\s+false/.test(form),
      commentsFailure: null,
      progress: 0,
      imported: 0,
      skipped: 0,
      failed: 0,
      startedAt: new Date().toISOString(),
      finishedAt: null,
      problems: [],
    })
    return send(response, 202, blog.imports.get(archived))
  }
  const [, channel, tail] = /^\/(-?\d+)(\/import)?$/.exec(path) ?? []
  const own = channel && blog.channels.some((c) => c.channel === channel)
  if (channel && !tail && request.method === 'DELETE') {
    if (!own) return send(response, 404, { status: 404, code: 'not_found' })
    // What becomes of the carried-over posts (E19-18): kept or hidden; anything else is refused.
    if (!['keep', 'hide', null].includes(url.searchParams.get('posts')))
      return send(response, 400, { status: 400, errors: { posts: ['Выберите «keep» или «hide».'] } })
    blog.channels = blog.channels.filter((c) => c.channel !== channel)
    const run = blog.imports.get(channel)
    if (run?.status === 'running') Object.assign(run, { status: 'stopped', stopReason: 'unlinked' })
    return send(response, 204)
  }
  if (channel && tail && request.method === 'GET') {
    const run = telegramImportStep(blog, channel)
    return run ? send(response, 200, run) : send(response, 404, { status: 404, code: 'not_found' })
  }
  if (channel && tail && request.method === 'POST') {
    if (!own) return send(response, 404, { status: 404, code: 'channel_not_linked' })
    const choices = JSON.parse((await readBody(request)) || '{}') ?? {}
    const run = blog.imports.get(channel)
    if (run && run.status !== 'finished')
      Object.assign(run, { status: 'running', stopReason: null, progress: 0 })
    else
      blog.imports.set(channel, {
        id: randomUUID(),
        channel,
        status: 'running',
        source: 'gateway',
        stopReason: null,
        since: choices.since ?? null,
        copyMedia: choices.copyMedia ?? true,
        includeReposts: choices.includeReposts ?? false,
        importComments: choices.importComments ?? true,
        commentsFailure: null,
        progress: 0,
        imported: 0,
        skipped: 0,
        failed: 0,
        startedAt: new Date().toISOString(),
        finishedAt: null,
        problems: [],
      })
    return send(response, 202, blog.imports.get(channel))
  }
  return send(response, 404, { status: 404, code: 'not_found' })
}

async function telegramSeen(request, response, url) {
  const blog = telegramOf(url.searchParams.get('client') ?? '')
  const input = JSON.parse((await readBody(request)) || '{}')
  if (input.unavailable) blog.unavailable.add(input.channel)
  if (blog.request)
    blog.request.seen = {
      channel: input.channel,
      title: input.title ?? null,
      url: input.url ?? null,
      seenAt: new Date().toISOString(),
    }
  return send(response, blog.request ? 204 : 409)
}

// «Показывать, когда я онлайн» (E04-09, ADR-0231): GET and PUT /api/v1/profiles/me/presence, kept per client address. The
// hub here answers a new `presence:<account>` with «not online» as the real one does; a test pushes the changes itself.
const hiddenPresence = new Map() // client address -> boolean

async function blogPresenceRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (request.method === 'PUT')
    hiddenPresence.set(clientOf(request), JSON.parse((await readBody(request)) || '{}').showOnline !== true)
  return send(response, 200, { showOnline: !(hiddenPresence.get(clientOf(request)) ?? false) })
}

// The privacy of the own blog (E04-10, ADR-0128): GET and PUT /api/v1/profiles/me/privacy, kept per client address like
// the edits. A hidden own blog answers a guest of the same address with its name, nickname and avatar only.
const privacy = new Map() // client address -> { hiddenProfile, showPostsToEveryone }
const privacyOf = (request) =>
  privacy.get(clientOf(request)) ?? { hiddenProfile: false, showPostsToEveryone: true }

async function privacyRoute(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (request.method === 'PUT') {
    const input = JSON.parse((await readBody(request)) || '{}')
    privacy.set(clientOf(request), {
      hiddenProfile: input.hiddenProfile === true,
      showPostsToEveryone: input.showPostsToEveryone !== false,
    })
  }
  return send(response, 200, privacyOf(request))
}

async function saveGeneral(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  // What is left out keeps its value (E02-09, ADR-0230); a request that names nothing is refused.
  const given = Object.keys(generalChoices).filter((name) => input[name] != null)
  const wrong = given.filter((name) => !generalChoices[name].includes(input[name]))
  if (given.length === 0) wrong.push('theme')
  if (wrong.length > 0)
    return send(response, 400, {
      status: 400,
      code: 'validation_failed',
      errors: Object.fromEntries(wrong.map((name) => [name, ['invalid']])),
    })
  preferences.set(generalKey(request), {
    ...preferencesOf(request).general,
    ...Object.fromEntries(given.map((name) => [name, input[name]])),
  })
  return send(response, 200, preferencesOf(request))
}

// The «Эмбед» block (E05-14, ADR-0140): GET /api/v1/editor/embeds recognises a YouTube or Telegram link as the
// server's allow list does (the rest of the list is EmbedBlockTests'), anything else is embed_unsupported; GET
// /api/v1/link-preview (ADR-0138) titles a link by its host, and a host ending in .invalid has no preview.
function recognizeEmbed(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const link = url.searchParams.get('url') ?? ''
  if (!/^https?:\/\/[^\s/@]+\/?\S*$/i.test(link))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { url: ['Not a link.'] } })
  const youtube = /^https:\/\/(?:www\.)?(?:youtu\.be\/|youtube\.com\/watch\?v=)([A-Za-z0-9_-]{11})/.exec(link)
  if (youtube)
    return send(response, 200, {
      service: 'youtube',
      id: youtube[1],
      url: `https://www.youtube.com/watch?v=${youtube[1]}`,
    })
  const telegram = /^https:\/\/t\.me\/([A-Za-z][A-Za-z0-9_]{3,31})\/(\d+)$/.exec(link)
  if (telegram) {
    const id = `${telegram[1].toLowerCase()}/${telegram[2]}`
    return send(response, 200, { service: 'telegram', id, url: `https://t.me/${id}` })
  }
  return send(response, 422, { status: 422, code: 'embed_unsupported' })
}

// The GIF search (E06-11, ADR-0162) as the API's fake provider answers it: GET /api/v1/gifs/status is on unless the
// client address was switched off with POST /__gifs-off (the API without the provider's key); GET /gifs/search finds
// the GIFs whose title holds the query, twelve a page, the trending ones without it; GET /gifs/preview?ref= gives a
// tiny GIF (the API passes the provider's preview on: the browser never contacts the provider); POST /gifs/pick
// becomes the address's upload; the favourites are kept per address.
const gifTitles = [
  'Кот машет лапой',
  'Собака улыбается',
  'Аплодисменты',
  'Танец радости',
  'Кот удивлён',
  'Ура!',
]
const gifCatalogue = Array.from({ length: 30 }, (_, i) => ({
  id: `fake-${i + 1}`,
  title: `${gifTitles[i % gifTitles.length]} ${i + 1}`,
  width: 480,
  height: 270,
}))
const gifPixel = Buffer.from('R0lGODlhAQABAIAAAP///wAAACH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==', 'base64')
const gifsOff = new Set() // client addresses
const gifFavourites = new Map() // client -> gif ids, the newest first

function gifView(request, gif) {
  const kept = gifFavourites.get(clientOf(request)) ?? []
  return {
    ref: `fake-ref.${gif.id}`,
    id: gif.id,
    title: gif.title,
    width: gif.width,
    height: gif.height,
    favourite: kept.includes(gif.id),
  }
}

function gifOf(ref) {
  const id = typeof ref === 'string' && ref.startsWith('fake-ref.') ? ref.slice('fake-ref.'.length) : ''
  return gifCatalogue.find((gif) => gif.id === id) ?? null
}

async function gifRequest(request, response, url) {
  const off = gifsOff.has(clientOf(request))
  if (url.pathname === '/api/v1/gifs/status') return send(response, 200, { enabled: !off })
  if (url.pathname === '/api/v1/gifs/preview') {
    if (!gifOf(url.searchParams.get('ref'))) return send(response, 404, { status: 404, code: 'not_found' })
    response.writeHead(200, {
      ...cors,
      'content-type': 'image/gif',
      'cache-control': 'private, max-age=86400',
    })
    return response.end(gifPixel)
  }
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  if (off) return send(response, 404, { status: 404, code: 'gifs_disabled' })
  const client = clientOf(request)
  const kept = gifFavourites.get(client) ?? []
  if (url.pathname === '/api/v1/gifs/search' && request.method === 'GET') {
    const q = (url.searchParams.get('q') ?? '').trim().toLowerCase()
    const found = q ? gifCatalogue.filter((gif) => gif.title.toLowerCase().includes(q)) : gifCatalogue
    const from = Number(url.searchParams.get('cursor') ?? 0) || 0
    const page = found.slice(from, from + 12)
    const next = from + page.length < found.length ? String(from + page.length) : null
    return send(response, 200, { items: page.map((gif) => gifView(request, gif)), next })
  }
  if (url.pathname === '/api/v1/gifs/favourites' && request.method === 'GET') {
    const items = kept.map((id) => gifCatalogue.find((gif) => gif.id === id)).filter(Boolean)
    return send(response, 200, { items: items.map((gif) => gifView(request, gif)), next: null })
  }
  const input = ['POST', 'PUT'].includes(request.method) ? JSON.parse((await readBody(request)) || '{}') : {}
  if (url.pathname === '/api/v1/gifs/favourites' && request.method === 'PUT') {
    const gif = gifOf(input.ref)
    if (!gif)
      return send(response, 400, {
        status: 400,
        code: 'validation',
        errors: { ref: ['Ссылка на GIF устарела.'] },
      })
    if (!kept.includes(gif.id)) gifFavourites.set(client, [gif.id, ...kept])
    return send(response, 204)
  }
  const removed = /^\/api\/v1\/gifs\/favourites\/([^/]+)$/.exec(url.pathname)
  if (removed && request.method === 'DELETE') {
    gifFavourites.set(
      client,
      kept.filter((id) => id !== decodeURIComponent(removed[1])),
    )
    return send(response, 204)
  }
  if (url.pathname === '/api/v1/gifs/pick' && request.method === 'POST') {
    const gif = gifOf(input.ref)
    if (!gif)
      return send(response, 400, {
        status: 400,
        code: 'validation',
        errors: { ref: ['Ссылка на GIF устарела.'] },
      })
    const file = { client, id: randomUUID(), jpeg: false, size: gifPixel.length }
    uploads.push(file)
    return send(response, 201, {
      id: file.id,
      kind: 'image',
      contentType: 'image/gif',
      size: file.size,
      fileName: `${gif.id}.gif`,
      createdAt: new Date().toISOString(),
      preview: null,
    })
  }
  return send(response, 404, { status: 404, code: 'not_found' })
}

function linkPreview(request, response, url) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  let link
  try {
    link = new URL(url.searchParams.get('url') ?? '')
  } catch {
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { url: ['Not a link.'] } })
  }
  if (link.hostname.endsWith('.invalid'))
    return send(response, 422, { status: 422, code: 'link_preview_unavailable' })
  return send(response, 200, {
    url: link.href,
    host: link.hostname,
    title: `Страница ${link.hostname}`,
    description: null,
    siteName: null,
    imageUrl: null,
    authorName: null,
    provider: null,
    embedUrl: null,
  })
}

// The «Ссылка-карточка» block (E05-13, ADR-0144): POST /api/v1/link-cards makes the card of a link as the server does —
// titled by its host, its picture «copied» as an upload of the caller — and keeps it per account and link; a host
// ending in .invalid has no preview, so the link stays a plain address. Saving a post fills its link blocks from these
// cards, whatever the client sent.
const linkCards = new Map() // `${account} ${url}` -> card

function linkCardOf(account, href) {
  let link
  try {
    link = new URL(href)
  } catch {
    return null
  }
  if (!/^https?:$/.test(link.protocol) || link.hostname.endsWith('.invalid')) return null
  link.hash = ''
  const key = `${account} ${link.href}`
  if (!linkCards.has(key))
    linkCards.set(key, {
      url: link.href,
      host: link.hostname,
      title: `Страница ${link.hostname}`,
      description: `Описание страницы ${link.hostname}`,
      siteName: `Сайт ${link.hostname}`,
      image: randomUUID(),
    })
  return linkCards.get(key)
}

function fillLinkCards(body, account) {
  for (const block of body?.blocks ?? []) {
    if (block?.type !== 'link' || typeof block.data?.url !== 'string') continue
    const card = linkCardOf(account, block.data.url)
    block.data = {
      url: block.data.url,
      title: card?.title ?? '',
      description: card?.description ?? '',
      siteName: card?.siteName ?? '',
      image: card?.image ?? '',
    }
  }
}

async function makeLinkCard(request, response) {
  const account = subject(request)
  if (!account) return send(response, 401, { status: 401, code: 'unauthorized' })
  const input = JSON.parse((await readBody(request)) || '{}')
  if (typeof input.url !== 'string' || !/^https?:\/\/[^\s/@]+\/?\S*$/i.test(input.url))
    return send(response, 400, { status: 400, code: 'validation_failed', errors: { url: ['Not a link.'] } })
  const card = linkCardOf(account, input.url)
  if (!card) return send(response, 422, { status: 422, code: 'link_card_unavailable' })
  return send(response, 200, {
    ...card,
    imageUrl: `http://127.0.0.1:${port}/__images/${card.image}-640.webp`,
  })
}

async function uploadMedia(request, response) {
  if (!subject(request)) return send(response, 401, { status: 401, code: 'unauthorized' })
  const body = await readBytes(request)
  // The part's content starts after the blank line that ends its headers.
  const start = body.indexOf('\r\n\r\n') + 4
  const jpeg = body[start] === 0xff && body[start + 1] === 0xd8 && body[start + 2] === 0xff
  if (isVideo(body, start)) return uploadVideo(request, response, body.length)
  const attachment = attachmentOf(body, start)
  if (attachment) return uploadAttachment(request, response, body, start, attachment)
  if (!jpeg) return send(response, 415, { status: 415, code: 'media_type_unsupported' })
  const file = { client: clientOf(request), id: randomUUID(), jpeg, size: body.length }
  uploads.push(file)
  return send(response, 201, {
    id: file.id,
    kind: 'image',
    contentType: 'image/jpeg',
    size: file.size,
    fileName: 'avatar.jpg',
    createdAt: new Date().toISOString(),
    preview: null,
  })
}

// Videos (E06-06, E06-14, ADR-0135, ADR-0136): POST /api/v1/media takes an MP4 (`ftyp` at the fifth byte) as a video
// whose processing is pending; GET /api/v1/media/{id}/video gives its state to the client address that uploaded it
// (404 to anyone else) and GET /api/v1/media/{id}/video/poster.jpg the poster of a ready one. The workers host stands
// in as POST /__video-progress with the client address in `x-forwarded-for`: it moves the address's latest video to the
// state in the body ({ status, progress, failure }) and tells the address's open tabs `media.video`, unless the body
// says `silent` (an event lost in a break of the channel).
const videos = new Map() // id -> { client, state }

// Audio and attached files (E05-18, ADR-0158): POST /api/v1/media takes an MP3 (`ID3`) as audio and a PDF (`%PDF-`) as
// a file, with the name of the multipart part; GET /api/v1/media/{id}/file gives the file back as a download under that
// name. The type and size checks themselves are the backend's (UploadRulesTests, AttachmentApiTests).
const attachments = new Map() // id -> { name, contentType, bytes }

function attachmentOf(body, start) {
  const head = body.subarray(start, start + 5).toString('latin1')
  if (head.startsWith('ID3')) return { kind: 'audio', contentType: 'audio/mpeg' }
  if (head === '%PDF-') return { kind: 'file', contentType: 'application/pdf' }
  return null
}

function uploadAttachment(request, response, body, start, { kind, contentType }) {
  const headers = body.subarray(0, start).toString('utf8')
  const fileName = /filename="([^"]*)"/.exec(headers)?.[1] ?? null
  const end = body.lastIndexOf('\r\n--')
  const bytes = body.subarray(start, end > start ? end : body.length)
  const id = randomUUID()
  uploads.push({ client: clientOf(request), id, jpeg: false, size: bytes.length })
  attachments.set(id, { name: fileName, contentType, bytes })
  return send(response, 201, {
    id,
    kind,
    contentType,
    size: bytes.length,
    fileName,
    createdAt: new Date().toISOString(),
    preview: null,
  })
}

function attachmentFile(response, id) {
  const file = attachments.get(id)
  if (!file || file.contentType !== 'application/pdf')
    return send(response, 404, { status: 404, code: 'not_found' })
  response.writeHead(200, {
    ...cors,
    'content-type': file.contentType,
    'content-disposition': `attachment; filename*=UTF-8''${encodeURIComponent(file.name ?? 'file.pdf')}`,
    'x-content-type-options': 'nosniff',
  })
  return response.end(file.bytes)
}

function isVideo(body, start) {
  return body.subarray(start + 4, start + 8).toString('latin1') === 'ftyp'
}

function videoState(id, patch = {}) {
  const ready = patch.status === 'ready'
  return {
    mediaId: id,
    status: 'pending',
    progress: 0,
    failure: null,
    width: ready ? 1280 : null,
    height: ready ? 720 : null,
    durationSeconds: ready ? 12 : null,
    qualities: ready ? ['360p', '720p'] : [],
    playlistUrl: ready ? `/api/v1/media/${id}/video/master.m3u8` : null,
    posterUrl: ready ? `/api/v1/media/${id}/video/poster.jpg` : null,
    ...patch,
  }
}

function uploadVideo(request, response, size) {
  const id = randomUUID()
  const video = { client: clientOf(request), state: videoState(id) }
  videos.set(id, video)
  uploads.push({ client: video.client, id, jpeg: false, size })
  return send(response, 201, {
    id,
    kind: 'video',
    contentType: 'video/mp4',
    size,
    fileName: 'clip.mp4',
    createdAt: new Date().toISOString(),
    preview: null,
    video: video.state,
  })
}

// The feed of the tag #видео (E06-07, ADR-0137): two published posts of anna, each with a ready video, kept out of
// every other feed. Their files are served by videoFile below: a master playlist of 360p, 720p and 1080p and the
// playlists of the qualities; the segments are never decoded (the e2e browser has no H.264), so they are not served.
const seededVideos = ['0195f3a0-0000-7000-8000-00000000f001', '0195f3a0-0000-7000-8000-00000000f002']
const videoPosts = seededVideos.map((media, index) => ({
  id: `0195f3a0-0000-7000-8000-00000000f1${index}0`,
  blogId: blogs[0].id,
  authorAccountId: blogs[0].owner,
  title: `Видео ${index + 1}`,
  slug: null,
  body: {
    version: 1,
    blocks: [
      { id: 'p', type: 'paragraph', data: { text: `Ролик номер ${index + 1}. #видео` } },
      { id: 'v', type: 'video', data: { media, caption: '' } },
    ],
  },
  status: 'published',
  origin: 'native',
  source: null,
  createdAt: '2026-11-21T10:00:00Z',
  updatedAt: '2026-11-21T10:00:00Z',
  publishedAt: `2026-11-21T1${1 - index}:00:00Z`,
  images: {},
  imagePreviews: {},
  viewCount: 0,
}))

const masterPlaylist = [
  '#EXTM3U',
  '#EXT-X-VERSION:3',
  '#EXT-X-STREAM-INF:BANDWIDTH=896000,RESOLUTION=640x360,NAME="360p"',
  '360p.m3u8',
  '#EXT-X-STREAM-INF:BANDWIDTH=2928000,RESOLUTION=1280x720,NAME="720p"',
  '720p.m3u8',
  '#EXT-X-STREAM-INF:BANDWIDTH=5160000,RESOLUTION=1920x1080,NAME="1080p"',
  '1080p.m3u8',
  '',
].join('\n')

/** A file of a ready video (GET /api/v1/media/{id}/video/{name}): the poster, the master or a quality's playlist. */
function videoFile(response, id, name) {
  const ready = seededVideos.includes(id) || videos.get(id)?.state.status === 'ready'
  if (!ready) return send(response, 404, { status: 404, code: 'not_found' })
  if (name === 'poster.jpg') {
    response.writeHead(200, { 'content-type': 'image/webp', 'cache-control': 'public, max-age=31536000' })
    return response.end(pixel)
  }
  const quality = /^(360p|720p|1080p)\.m3u8$/.exec(name)
  if (name !== 'master.m3u8' && !quality) return send(response, 404, { status: 404, code: 'not_found' })
  const text = quality
    ? `#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXTINF:4.0,\n${quality[1]}_000.ts\n#EXT-X-ENDLIST\n`
    : masterPlaylist
  response.writeHead(200, { 'content-type': 'application/vnd.apple.mpegurl' })
  return response.end(text)
}

function videoOf(request, response, id) {
  const video = videos.get(id)
  if (!subject(request) || !video || video.client !== clientOf(request))
    return send(response, 404, { status: 404, code: 'not_found' })
  return send(response, 200, video.state)
}

async function videoProgress(request, response) {
  const client = clientOf(request)
  const latest = [...videos.entries()].reverse().find(([, video]) => video.client === client)
  if (!latest) return send(response, 404, { status: 404, code: 'not_found' })
  const [id, video] = latest
  const { silent, ...patch } = JSON.parse((await readBody(request)) || '{}')
  video.state = videoState(id, patch)
  if (!silent) {
    const event = { topic: `account:${owner}`, type: 'media.video', data: video.state }
    for (const connection of connections.values())
      if (connection.open && connection.address === client)
        enqueue(connection, { type: 1, target: 'Receive', arguments: [event] })
  }
  return send(response, 200, video.state)
}

function profile(request, response, url) {
  const reader = subject(request)
  const view = (blog) => {
    const { owner: blogOwner, registeredAt, ...rest } = edited(blog, request)
    // A topic names its owner's personal blog (ADR-0082).
    const ownersBlog =
      blog.type === 'topic' && blogs.find((item) => item.type === 'personal' && item.owner === blogOwner)
    // A personal blog names its owner's account and whether the reader blocked it (E11-06, ADR-0091).
    const personal = blog.type === 'personal'
    const hidden = personal && blogOwner === owner && privacyOf(request).hiddenProfile
    // A guest gets of a hidden profile only its name, nickname and avatar (ADR-0128).
    const withheld =
      hidden && !reader ? { description: null, cover: null, subscriberCount: 0, subscriptionCount: null } : {}
    return {
      ...rest,
      ...withheld,
      hidden,
      noIndex: personal && blogOwner === owner && blogClosed(request),
      registeredAt: blogOwner === reader ? registeredAt : null,
      owner: ownersBlog ? { id: ownersBlog.id, name: ownersBlog.name, nickname: ownersBlog.nickname } : null,
      accountId: personal ? blogOwner : null,
      blocked:
        Boolean(reader) &&
        personal &&
        blogOwner !== reader &&
        blackListOf(request).some((entry) => entry.accountId === blogOwner),
    }
  }
  const [, kind, value] =
    url.pathname.match(/^\/api\/v1\/profiles\/(?:(by-nickname|by-account)\/)?([^/]+)$/) ?? []
  if (kind === 'by-account') {
    const personal = blogs.find((blog) => blog.type === 'personal' && blog.owner === value)
    return personal
      ? send(response, 200, view(personal))
      : send(response, 404, { status: 404, code: 'profile_not_found' })
  }
  if (value === 'me' && !kind) {
    const own = blogs.find((blog) => reader && blog.owner === reader)
    return own ? send(response, 200, view(own)) : send(response, 401, { status: 401, code: 'unauthorized' })
  }
  const nickname = decodeURIComponent(value ?? '')
    .replace(/^@/, '')
    .toLowerCase()
  if (kind && nickname === 'broken') return send(response, 500, { status: 500, code: 'internal' })
  // A client's new nickname (changeNickname) names the own blog for that client only.
  const renamed =
    kind && blogs.find((blog) => blog.owner === owner && edits.get(clientOf(request))?.nickname === nickname)
  const found =
    renamed ||
    [...blogs, ...createdTopics].find((blog) => (kind ? blog.nickname === nickname : blog.id === value))
  return found
    ? send(response, 200, view(found))
    : send(response, 404, { status: 404, code: 'profile_not_found' })
}

function state(client) {
  return {
    connections: [...connections.values()]
      .filter((connection) => !client || connection.client === client)
      .map(({ ticket, open, handshake, topics }) => ({
        ticket,
        open,
        handshake,
        topics: [...topics],
      })),
  }
}

createServer(async (request, response) => {
  const url = new URL(request.url ?? '/', `http://127.0.0.1:${port}`)
  // Credentialed requests (the registration's cookie) need the caller's origin, not '*'.
  response.setHeader('access-control-allow-origin', request.headers.origin ?? '*')
  if (request.method === 'OPTIONS') return send(response, 204)

  if (url.pathname === '/') return send(response, 200, { ok: true })
  const client = url.searchParams.get('client')
  if (url.pathname === '/__realtime' && request.method === 'GET') return send(response, 200, state(client))
  if (url.pathname === '/__realtime/drop' && request.method === 'POST') {
    for (const connection of connections.values())
      if (connection.open && (!client || connection.client === client)) close(connection)
    return send(response, 200, state(client))
  }
  if (url.pathname === '/__realtime/push' && request.method === 'POST') {
    const event = JSON.parse(await readBody(request))
    for (const connection of connections.values())
      if (!client || connection.client === client)
        enqueue(connection, { type: 1, target: 'Receive', arguments: [event] })
    return send(response, 200, state(client))
  }

  if (url.pathname === '/__telegram-edit' && request.method === 'POST')
    return send(response, 201, telegramEdit(request, JSON.parse((await readBody(request)) || '{}')))
  if (url.pathname === '/__telegram-proposal' && request.method === 'POST')
    return send(response, 201, telegramProposal(request))
  if (url.pathname === '/__notification-arrival' && request.method === 'POST')
    return send(response, 201, notificationArrival(request))
  if (url.pathname === '/__dialog-arrival' && request.method === 'POST')
    return send(response, 201, dialogArrival(request, JSON.parse((await readBody(request)) || '{}')))
  if (url.pathname === '/__dialog-peer-read' && request.method === 'POST')
    return send(response, 200, dialogPeerRead(request))
  if (url.pathname === '/__dialog-peer-action' && request.method === 'POST')
    return send(response, 200, dialogPeerAction(request, JSON.parse((await readBody(request)) || '{}')))
  if (url.pathname === '/__dialog-refusal' && request.method === 'POST') {
    dialogRefusals.set(clientOf(request), JSON.parse((await readBody(request)) || '{}').code ?? null)
    return send(response, 200, { code: dialogRefusals.get(clientOf(request)) })
  }
  if (url.pathname === '/__dialog-lose-answers' && request.method === 'POST') {
    lostAnswers.set(clientOf(request), Number(JSON.parse((await readBody(request)) || '{}').count ?? 1))
    return send(response, 200, { lost: lostAnswers.get(clientOf(request)) })
  }
  if (url.pathname === '/__comment-arrival' && request.method === 'POST')
    return send(response, 201, commentArrival(JSON.parse((await readBody(request)) || '{}')))
  if (url.pathname === '/__held' && request.method === 'POST') {
    holds.set(client ?? '', JSON.parse((await readBody(request)) || '{}'))
    return send(response, 204)
  }
  if (url.pathname === '/__comment-moderator' && request.method === 'POST') {
    commentModerators.add(client ?? '')
    return send(response, 204)
  }
  if (url.pathname === '/__restrictions' && request.method === 'POST') {
    restrictions.set(client ?? '', JSON.parse((await readBody(request)) || '[]'))
    return send(response, 204)
  }
  if (url.pathname === '/__feature-flags' && request.method === 'POST') {
    featureFlags.set(client ?? '', JSON.parse((await readBody(request)) || '{}'))
    return send(response, 204)
  }
  if (url.pathname === '/__home-pin' && request.method === 'POST') {
    const { postId } = JSON.parse((await readBody(request)) || '{}')
    if (postId) homePins.set(client ?? '', postId)
    else homePins.delete(client ?? '')
    return send(response, 204)
  }
  if (url.pathname === '/__warning' && request.method === 'POST') {
    const { postId, text } = JSON.parse((await readBody(request)) || '{}')
    const own = warnings.get(client ?? '') ?? new Map()
    if (text) own.set(postId, text)
    else own.delete(postId)
    warnings.set(client ?? '', own)
    return send(response, 204)
  }
  if (url.pathname === '/__editorial' && request.method === 'POST') {
    const { postIds } = JSON.parse((await readBody(request)) || '{}')
    editorialMarks.set(client ?? '', postIds ?? [])
    return send(response, 204)
  }
  if (url.pathname === '/__fresh-arrival' && request.method === 'POST')
    return send(response, 201, freshArrival(client ?? '', JSON.parse((await readBody(request)) || '{}')))

  // Product analytics (E17-09, ADR-0268): the funnel steps the site's server passed on, with the headers they came
  // with, read back with GET /__funnel-steps?attempt= — so a test sees what reached the API and that no session did.
  if (url.pathname === '/api/v1/analytics/funnel-steps' && request.method === 'POST') {
    const step = JSON.parse((await readBody(request)) || '{}')
    funnelSteps.push({ ...step, authorization: request.headers.authorization ?? null })
    response.writeHead(204)
    return response.end()
  }
  if (url.pathname === '/__funnel-steps' && request.method === 'GET')
    return send(
      response,
      200,
      funnelSteps.filter((step) => step.attempt === url.searchParams.get('attempt')),
    )

  if (url.pathname === '/__letters' && request.method === 'GET') {
    const to = url.searchParams.get('to')
    return send(
      response,
      200,
      letters.filter((letter) => letter.to === to),
    )
  }
  if (url.pathname === '/api/v1/sign-in/captcha' && request.method === 'GET')
    return send(response, 200, {
      provider: 'fake',
      algorithm: null,
      challenge: null,
      salt: null,
      signature: null,
      maxNumber: null,
    })
  if (url.pathname.startsWith('/api/v1/sign-in/external') && request.method === 'GET')
    return externalSignIn(request, response, url)
  if (
    (url.pathname === '/api/v1/account/identities' && request.method === 'GET') ||
    (url.pathname.startsWith('/api/v1/account/identities/') && request.method === 'DELETE')
  )
    return identitiesRoute(request, response, url)
  if (url.pathname.startsWith('/api/v1/sign-in/') && request.method === 'POST')
    return signIn(request, response, url)
  if (url.pathname.startsWith('/api/v1/registration') && request.method === 'POST')
    return registration(request, response, url)
  if (url.pathname.startsWith('/api/v1/password-reset') && request.method === 'POST')
    return passwordReset(request, response, url)
  if (url.pathname === '/api/v1/account/password' && request.method === 'PUT')
    return changePassword(request, response)
  if (
    (url.pathname === '/api/v1/account/email' && (request.method === 'GET' || request.method === 'PUT')) ||
    (url.pathname === '/api/v1/account/email/confirmation' && request.method === 'POST')
  )
    return accountEmailRoute(request, response, url)
  if (
    (url.pathname === '/api/v1/account/sessions' && request.method === 'GET') ||
    (url.pathname === '/api/v1/account/sessions/sign-out-others' && request.method === 'POST') ||
    (url.pathname.startsWith('/api/v1/account/sessions/') && request.method === 'DELETE')
  )
    return accountSessionsRoute(request, response, url)
  if (url.pathname === '/api/v1/account/sign-ins' && request.method === 'GET')
    return accountSignInsRoute(request, response)
  if (
    (url.pathname === '/api/v1/account/lifecycle' && request.method === 'GET') ||
    (['/api/v1/account/lifecycle/freeze', '/api/v1/account/lifecycle/deletion'].includes(url.pathname) &&
      ['PUT', 'DELETE'].includes(request.method))
  )
    return accountLifecycleRoute(request, response, url)
  if (
    (url.pathname === '/api/v1/preferences/me/blocks' && request.method === 'GET') ||
    (url.pathname.startsWith('/api/v1/preferences/me/blocks/') && ['PUT', 'DELETE'].includes(request.method))
  )
    return blocksRoute(request, response, url)
  if (
    (url.pathname === '/api/v1/preferences/me/hidden' && request.method === 'GET') ||
    (/^\/api\/v1\/preferences\/me\/hidden\/topics\/[^/]+$/.test(url.pathname) && request.method === 'GET') ||
    (/^\/api\/v1\/preferences\/me\/hidden\/(posts|topics)\/[^/]+$/.test(url.pathname) &&
      ['PUT', 'DELETE'].includes(request.method))
  )
    return hiddenRoute(request, response, url)
  if (url.pathname === '/api/v1/search/suggestions' && request.method === 'GET')
    return searchSuggestions(response, url)
  if (url.pathname === '/api/v1/recommendations' && request.method === 'GET')
    return recommendedPostsRoute(request, response)
  if (url.pathname === '/api/v1/rating/blogs' && request.method === 'GET')
    return blogRating(request, response, url)
  if (url.pathname === '/api/v1/rating/blogs/interesting' && request.method === 'GET')
    return interestingBlogs(request, response, url)
  if (url.pathname === '/api/v1/search/blogs' && request.method === 'GET')
    return searchResultBlogs(request, response, url)
  if (url.pathname === '/api/v1/tags/suggestions' && request.method === 'GET')
    return tagSuggestions(response, url)
  if (url.pathname === '/api/v1/search/posts' && request.method === 'GET')
    return searchResultPosts(response, url)
  if (
    (url.pathname === '/api/v1/notifications/me' && request.method === 'GET') ||
    (url.pathname === '/api/v1/notifications/me/unread' && request.method === 'GET') ||
    (url.pathname === '/api/v1/notifications/me/read' && request.method === 'POST') ||
    (url.pathname === '/api/v1/notifications/me/read-all' && request.method === 'POST') ||
    (/^\/api\/v1\/notifications\/me\/[0-9a-f-]{36}$/.test(url.pathname) && request.method === 'GET')
  )
    return notificationsRoute(request, response, url)
  if (
    (url.pathname === '/api/v1/dialogs' || url.pathname === '/api/v1/dialogs/unread') &&
    request.method === 'GET'
  )
    return dialogsRoute(request, response, url)
  if (url.pathname === '/api/v1/media/private' && request.method === 'POST')
    return uploadPrivateImage(request, response)
  if (/^\/api\/v1\/dialogs\/[0-9a-f-]{36}\/images\/[0-9a-f-]{36}$/.test(url.pathname))
    return dialogImage(request, response, url)
  if (/^\/api\/v1\/dialogs\/[0-9a-f-]{36}\/messages\/[0-9a-f-]{36}$/.test(url.pathname))
    return dialogMessageRoute(request, response, url)
  if (/^\/api\/v1\/dialogs\/with\/[0-9a-f-]{36}(\/messages)?$/.test(url.pathname))
    return dialogWithRoute(request, response, url)
  if (/^\/api\/v1\/dialogs\/[0-9a-f-]{36}(\/(messages|read))?$/.test(url.pathname))
    return dialogRoute(request, response, url)
  if (
    (url.pathname === '/api/v1/notifications/push/key' && request.method === 'GET') ||
    (url.pathname === '/api/v1/notifications/me/push-subscriptions' && request.method === 'POST') ||
    (url.pathname === '/api/v1/notifications/me/push-subscriptions/remove' && request.method === 'POST')
  )
    return pushRoute(request, response, url)
  if (url.pathname === '/api/v1/moderation/reasons' && request.method === 'GET')
    return bearer(request)
      ? send(response, 200, sanctionReasons)
      : send(response, 401, { code: 'unauthorized' })
  if (
    (/^\/api\/v1\/moderation\/posts\/[^/]+\/topic-pin$/.test(url.pathname) &&
      ['PUT', 'DELETE'].includes(request.method)) ||
    (/^\/api\/v1\/moderation\/posts\/[^/]+\/sanctions\/topic_removal$/.test(url.pathname) &&
      request.method === 'POST')
  )
    return moderateTopicPost(request, response, url)
  if (
    (/^\/api\/v1\/moderation\/posts\/[^/]+\/comment-sanctions$/.test(url.pathname) &&
      request.method === 'GET') ||
    (/^\/api\/v1\/moderation\/comments\/[^/]+\/sanctions\/comment_(deletion|thread_hiding)$/.test(
      url.pathname,
    ) &&
      ['POST', 'DELETE'].includes(request.method)) ||
    (/^\/api\/v1\/moderation\/comments\/[^/]+\/guest-erasure$/.test(url.pathname) &&
      request.method === 'POST')
  )
    return commentSanctionRoute(request, response, url)
  if (url.pathname === '/api/v1/moderation/appeals/mine' && request.method === 'GET')
    return appealsRoute(request, response, '')
  if (url.pathname === '/api/v1/moderation/appeals' && request.method === 'POST')
    return appealsRoute(request, response, await readBody(request))
  if (url.pathname === '/api/v1/moderation/me/restrictions' && request.method === 'GET')
    return bearer(request)
      ? send(response, 200, restrictions.get(clientOf(request)) ?? [])
      : send(response, 401, { code: 'unauthorized' })
  if (url.pathname.startsWith('/api/v1/pages/') && request.method === 'GET') {
    const page = staticPages[url.pathname.slice('/api/v1/pages/'.length)]
    return page ? send(response, 200, page) : send(response, 404, { code: 'pages.not_found' })
  }
  if (url.pathname === '/api/v1/feature-flags' && request.method === 'GET')
    return send(response, 200, { flags: { ...defaultFeatureFlags, ...featureFlags.get(clientOf(request)) } })
  if (url.pathname === '/api/v1/reactions/set' && request.method === 'GET')
    return send(response, 200, reactionSet)
  if (
    /^\/api\/v1\/notifications\/me\/muted-threads\/[^/]+$/.test(url.pathname) &&
    ['GET', 'PUT', 'DELETE'].includes(request.method)
  )
    return mutedThreadRoute(request, response, url)
  if (
    /^\/api\/v1\/notifications\/unsubscribe(\/check|\/undo)?$/.test(url.pathname) &&
    request.method === 'POST'
  )
    return unsubscribeRoute(request, response, url)
  if (url.pathname === '/api/v1/notifications/me/settings' && ['GET', 'PUT'].includes(request.method))
    return notificationSettingsRoute(request, response)
  if (url.pathname === '/api/v1/preferences/me' && request.method === 'GET')
    return ownPreferences(request, response)
  if (url.pathname === '/api/v1/preferences/me/general' && request.method === 'PUT')
    return saveGeneral(request, response)
  if (url.pathname === '/api/v1/preferences/me/feeds/my' && request.method === 'PUT')
    return saveMyFeedSort(request, response)
  if (url.pathname === '/api/v1/preferences/me/feeds' && request.method === 'PUT')
    return saveFeeds(request, response)
  if (url.pathname === '/api/v1/preferences/me/messages' && request.method === 'PUT')
    return saveMessagePreferences(request, response)
  if (url.pathname === '/api/v1/profiles/me' && request.method === 'PUT')
    return editProfile(request, response)
  if (url.pathname === '/api/v1/profiles/me/presence' && ['GET', 'PUT'].includes(request.method))
    return blogPresenceRoute(request, response)
  if (url.pathname === '/api/v1/profiles/me/indexing' && ['GET', 'PUT'].includes(request.method))
    return blogIndexingRoute(request, response)
  if (
    url.pathname === '/api/v1/profiles/me/channels' ||
    url.pathname.startsWith('/api/v1/profiles/me/channels/')
  )
    return telegramChannelsRoute(request, response, url)
  if (url.pathname === '/__telegram/seen' && request.method === 'POST')
    return telegramSeen(request, response, url)
  if (url.pathname === '/api/v1/profiles/me/privacy' && ['GET', 'PUT'].includes(request.method))
    return privacyRoute(request, response)
  if (url.pathname === '/api/v1/profiles/me/comments' && ['GET', 'PUT'].includes(request.method))
    return commentDefaultRoute(request, response)
  if (url.pathname === '/api/v1/profiles/me/onboarding' && request.method === 'POST')
    return finishOnboarding(request, response)
  if (url.pathname === '/__newcomer' && request.method === 'POST') {
    const client = url.searchParams.get('client') ?? ''
    onboarding.set(client, 'pending')
    edits.set(client, { ...edits.get(client), name: null })
    return send(response, 204)
  }
  if (url.pathname === '/api/v1/profiles/me/nickname/check' && request.method === 'GET')
    return checkNickname(request, response, url)
  if (url.pathname === '/api/v1/profiles/me/nickname' && request.method === 'PUT')
    return changeNickname(request, response)
  if (url.pathname === '/api/v1/profiles/me/cover' && ['PUT', 'DELETE'].includes(request.method))
    return setCover(request, response)
  if (url.pathname.startsWith('/api/v1/profiles/') && request.method === 'GET')
    return profile(request, response, url)
  const [, subscriptionBlog] = url.pathname.match(/^\/api\/v1\/blogs\/([^/]+)\/subscription$/) ?? []
  if (subscriptionBlog && ['PUT', 'DELETE'].includes(request.method))
    return changeSubscription(request, response, subscriptionBlog)
  const [, bellBlog] = url.pathname.match(/^\/api\/v1\/blogs\/([^/]+)\/subscription\/notifications$/) ?? []
  if (bellBlog && ['PUT', 'DELETE'].includes(request.method)) return changeBell(request, response, bellBlog)
  const [, listedBlog, listKind] =
    url.pathname.match(/^\/api\/v1\/blogs\/([^/]+)\/(subscribers|subscriptions)$/) ?? []
  if (listedBlog && request.method === 'GET')
    return listKind === 'subscribers'
      ? subscriberList(request, response, url, listedBlog)
      : subscriptionList(request, response, url, listedBlog)
  if (url.pathname === '/api/v1/subscriptions' && request.method === 'GET')
    return ownSubscriptionList(request, response, url)
  if (url.pathname === '/api/v1/subscriptions/marks' && request.method === 'GET')
    return subscriptionMarks(request, response, url)
  if (url.pathname === '/api/v1/subscriptions/unsubscribe' && request.method === 'POST')
    return unsubscribeFromMany(request, response)
  if (url.pathname === '/api/v1/bookmarks/posts' && request.method === 'GET')
    return feedBookmarks(request, response, url)
  const [, repliedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/replies$/) ?? []
  if (repliedPost && request.method === 'GET') return repliesRoute(request, response, repliedPost)
  const [, recommending] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/recommendations$/) ?? []
  if (recommending && request.method === 'GET') return recommendationsRoute(request, response, recommending)
  const [, repostedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/reposts$/) ?? []
  if (repostedPost && ['GET', 'POST'].includes(request.method))
    return repostsRoute(request, response, repostedPost)
  const [, bookmarkedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/bookmarks$/) ?? []
  if (bookmarkedPost && request.method === 'GET') return postBookmarks(request, response, bookmarkedPost)
  const [, bookmarkTarget, bookmarkId] =
    url.pathname.match(/^\/api\/v1\/(posts|comments)\/([^/]+)\/bookmark$/) ?? []
  if (bookmarkTarget && ['PUT', 'DELETE'].includes(request.method))
    return changeBookmark(request, response, bookmarkTarget === 'posts' ? 'post' : 'comment', bookmarkId)
  const [, reactedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/reactions$/) ?? []
  if (reactedPost && request.method === 'GET') return postReactions(request, response, reactedPost)
  const [, reactorsTarget, reactorsId] =
    url.pathname.match(/^\/api\/v1\/(posts|comments)\/([^/]+)\/reactors$/) ?? []
  if (reactorsTarget && request.method === 'GET')
    return reactorList(request, response, url, reactorsTarget === 'posts' ? 'post' : 'comment', reactorsId)
  const [, reactionTarget, reactionId] =
    url.pathname.match(/^\/api\/v1\/(posts|comments)\/([^/]+)\/reaction$/) ?? []
  if (reactionTarget && ['PUT', 'DELETE'].includes(request.method))
    return changeReaction(request, response, reactionTarget === 'posts' ? 'post' : 'comment', reactionId)
  if (
    /^\/api\/v1\/(posts\/[^/]+\/comments|comments\/[^/]+\/(branch|place))$/.test(url.pathname) &&
    request.method === 'GET'
  )
    return commentTree(request, response, url)
  const [, commentedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/comments$/) ?? []
  if (commentedPost && request.method === 'POST') return writeComment(request, response, commentedPost)
  const [, participantsPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/participants$/) ?? []
  if (participantsPost && request.method === 'GET')
    return postParticipants(request, response, url, participantsPost)
  const [, ownPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/comments\/mine$/) ?? []
  if (ownPost && request.method === 'GET') return ownComments(request, response, ownPost)
  const [, visitedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/comments\/visit$/) ?? []
  if (visitedPost && request.method === 'POST') return visitComments(request, response, visitedPost)
  if (url.pathname === '/api/v1/comments/popular' && request.method === 'GET')
    return popularComments(request, response, url)
  const [, commentedBlog] = url.pathname.match(/^\/api\/v1\/comments\/blogs\/([^/]+)$/) ?? []
  if (commentedBlog && request.method === 'GET') return blogComments(request, response, url, commentedBlog)
  const [, pinnedComment] = url.pathname.match(/^\/api\/v1\/comments\/([^/]+)\/pin$/) ?? []
  if (pinnedComment && ['PUT', 'DELETE'].includes(request.method))
    return pinComment(request, response, pinnedComment)
  const [, deletedThread] = url.pathname.match(/^\/api\/v1\/comments\/([^/]+)\/thread$/) ?? []
  if (deletedThread && request.method === 'DELETE')
    return deleteCommentThread(request, response, deletedThread)
  const [, changed] = url.pathname.match(/^\/api\/v1\/comments\/([^/]+)$/) ?? []
  if (changed && ['PATCH', 'DELETE'].includes(request.method))
    return changeComment(request, response, changed)
  // The view counter (E07-06, ADR-0071): reports are taken and not counted; the counts are the seeded viewCount.
  // e2e/views.spec.ts checks what the browser reports to the site's server. A signed-in opening goes into the
  // client's history of opened posts (E08-10, ADR-0195).
  const [, openedPost] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/open$/) ?? []
  if (openedPost && request.method === 'POST' && subject(request)) recordViewed(request, openedPost)
  if (
    /^\/api\/v1\/posts\/([^/]+\/(open|reading|read-through)|impressions)$/.test(url.pathname) &&
    request.method === 'POST'
  )
    return send(response, 204)
  if (/^\/api\/v1\/posts\/[^/]+\/pin$/.test(url.pathname) && ['PUT', 'DELETE'].includes(request.method))
    return pinPost(request, response, url)
  if (/^\/api\/v1\/posts\/[^/]+\/co-author(\/accept)?$/.test(url.pathname))
    return coAuthor(request, response, url)
  if (/^\/api\/v1\/posts\/[^/]+\/unpublish$/.test(url.pathname) && request.method === 'POST')
    return unpublishPost(request, response, url)
  if (
    (/^\/api\/v1\/posts\/[^/]+\/versions(\/\d+)?$/.test(url.pathname) && request.method === 'GET') ||
    (/^\/api\/v1\/posts\/[^/]+\/versions\/\d+\/restore$/.test(url.pathname) && request.method === 'POST')
  )
    return versionsOf(request, response, url)
  const [, audioOf] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/audio$/) ?? []
  if (audioOf && ['GET', 'PUT'].includes(request.method)) return postAudioRoute(request, response, audioOf)
  if (url.pathname === `/api/v1/media/${postAudioMedia}/audio` && request.method === 'GET')
    return postAudioFile(response)
  const [, summaryOf] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/summary$/) ?? []
  if (summaryOf && ['GET', 'PUT'].includes(request.method))
    return postSummaryRoute(request, response, summaryOf)
  const [, announcedOf] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/telegram-announcement$/) ?? []
  if (announcedOf && ['GET', 'POST'].includes(request.method))
    return telegramAnnouncementRoute(request, response, announcedOf)
  const [, editOf, applyEdit] =
    url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/telegram-edit(\/apply)?$/) ?? []
  if (
    editOf &&
    ((!applyEdit && ['GET', 'DELETE'].includes(request.method)) || (applyEdit && request.method === 'POST'))
  )
    return telegramEditRoute(request, response, editOf, Boolean(applyEdit))
  const [, statsOf] = url.pathname.match(/^\/api\/v1\/posts\/([^/]+)\/stats$/) ?? []
  if (statsOf && request.method === 'GET') return postStats(request, response, url, statsOf)
  const [, achievementsOf] = url.pathname.match(/^\/api\/v1\/achievements\/blogs\/([^/]+)$/) ?? []
  if (achievementsOf && request.method === 'GET') return blogAchievements(response, achievementsOf)
  const [, blogStatsOf] = url.pathname.match(/^\/api\/v1\/blogs\/([^/]+)\/stats$/) ?? []
  if (blogStatsOf && request.method === 'GET') return blogStats(request, response, url, blogStatsOf)
  if (url.pathname === '/api/v1/posts/drafts' && request.method === 'GET')
    return ownDrafts(request, response, url)
  if (url.pathname.startsWith('/api/v1/posts/') && request.method === 'GET')
    return post(request, response, url)
  if (url.pathname.startsWith('/api/v1/posts') && ['POST', 'PUT'].includes(request.method))
    return writePost(request, response, url)
  if (url.pathname.startsWith('/api/v1/posts/') && request.method === 'DELETE')
    return deletePost(request, response, url)
  if (url.pathname === '/api/v1/topics' && request.method === 'GET') return send(response, 200, topics())
  if (url.pathname === '/api/v1/topics' && request.method === 'POST') return createTopic(request, response)
  if (url.pathname === '/api/v1/topics/catalog' && request.method === 'GET')
    return topicCatalog(request, response, url)
  if (url.pathname === '/api/v1/topics/menu' && request.method === 'GET') return topicMenu(request, response)
  const [, managedTopic, managedPath] = url.pathname.match(/^\/api\/v1\/topics\/([0-9a-f-]{36})(\/.+)$/) ?? []
  if (managedTopic) return manageTopic(request, response, managedTopic, managedPath)
  if (url.pathname === '/api/v1/feeds/editorial' && request.method === 'GET')
    return editorialFeed(request, response, url)
  if (url.pathname === '/api/v1/feeds/fresh' && request.method === 'GET')
    return filteredFreshFeed(request, response, url)
  if (url.pathname === '/api/v1/feeds/popular' && request.method === 'GET')
    return popularFeed(request, response, url)
  if (url.pathname === '/api/v1/feeds/my' && request.method === 'GET') return myFeed(request, response, url)
  if (url.pathname === '/api/v1/feeds/viewed' && request.method === 'GET')
    return viewedFeed(request, response, url)
  if (url.pathname === '/api/v1/feeds/viewed' && request.method === 'DELETE')
    return clearViewed(request, response)
  if (url.pathname === '/api/v1/feeds/bookmarks' && request.method === 'GET')
    return bookmarkSection(request, response, url, 'post')
  if (url.pathname === '/api/v1/comments/bookmarks' && request.method === 'GET')
    return bookmarkSection(request, response, url, 'comment')
  if (url.pathname.startsWith('/api/v1/feeds/top/') && request.method === 'GET')
    return topFeed(request, response, url)
  if (url.pathname.startsWith('/api/v1/sitemap/') && request.method === 'GET') return sitemap(response, url)
  if (url.pathname.startsWith('/api/v1/feeds/blogs/') && request.method === 'GET')
    return blogFeed(request, response, url)
  if (url.pathname.startsWith('/api/v1/feeds/tags/') && request.method === 'GET')
    return tagFeed(request, response, url)
  if (url.pathname === '/api/v1/media' && request.method === 'POST') return uploadMedia(request, response)
  const download = /^\/api\/v1\/media\/([^/]+)\/file$/.exec(url.pathname)
  if (download && request.method === 'GET') return attachmentFile(response, download[1])
  if (url.pathname === '/api/v1/editor/embeds' && request.method === 'GET')
    return recognizeEmbed(request, response, url)
  if (url.pathname === '/api/v1/link-preview' && request.method === 'GET')
    return linkPreview(request, response, url)
  if (url.pathname.startsWith('/api/v1/gifs/')) return gifRequest(request, response, url)
  if (url.pathname === '/__gifs-off' && request.method === 'POST') {
    gifsOff.add(clientOf(request))
    return send(response, 204)
  }
  if (url.pathname === '/api/v1/link-cards' && request.method === 'POST')
    return makeLinkCard(request, response)
  const poll = /^\/api\/v1\/polls\/([^/]+)(\/vote)?$/.exec(url.pathname)
  if (poll && (poll[2] ? ['PUT', 'DELETE'].includes(request.method) : request.method === 'GET'))
    return pollRequest(request, response, poll[1], Boolean(poll[2]))
  const video = /^\/api\/v1\/media\/([^/]+)\/video(?:\/([a-z0-9_]+\.(?:m3u8|ts|jpg)))?$/.exec(url.pathname)
  if (video && request.method === 'GET')
    return video[2] ? videoFile(response, video[1], video[2]) : videoOf(request, response, video[1])
  const loop = /^\/api\/v1\/media\/([^/]+)\/loop\/loop\.(mp4|webm)$/.exec(url.pathname)
  if (loop && request.method === 'GET') {
    response.writeHead(200, {
      'content-type': loop[2] === 'mp4' ? 'video/mp4' : 'video/webm',
      'cache-control': 'public, max-age=31536000, immutable',
    })
    return response.end('stand-in loop')
  }
  if (url.pathname === '/__video-progress' && request.method === 'POST')
    return videoProgress(request, response)
  // imgproxy stands in: any delivered image is the same 1×1 WebP.
  if (url.pathname.startsWith('/__images/') && request.method === 'GET') {
    response.writeHead(200, { 'content-type': 'image/webp', 'cache-control': 'public, max-age=31536000' })
    return response.end(pixel)
  }
  if (url.pathname === '/__uploads' && request.method === 'GET')
    return send(
      response,
      200,
      uploads.filter((file) => file.client === url.searchParams.get('client')),
    )

  if (url.pathname === '/api/v1/realtime/tickets' && request.method === 'POST') {
    const token = bearer(request)
    // An expired access token is refused, as the real API does: the site must renew it first (E03-03).
    if (!token || expired(token)) return send(response, 401, { status: 401, code: 'unauthorized' })
    const ticket = randomBytes(32).toString('base64url')
    tickets.set(ticket, token)
    return send(response, 200, { ticket, expiresAt: new Date(Date.now() + 60_000).toISOString() })
  }

  if (url.pathname === `${hub}/negotiate` && request.method === 'POST') {
    const ticket = bearer(request) || url.searchParams.get('access_token')
    if (!tickets.has(ticket)) return send(response, 401)
    const token = randomBytes(16).toString('base64url')
    connections.set(token, {
      client: request.headers['x-e2e-client'] ?? null,
      // The client address, as the notifications are kept by it (E12-04): their change goes to this address's tabs.
      address: clientOf(request),
      ticket,
      open: true,
      handshake: false,
      topics: new Set(),
      queue: [],
      poll: null,
    })
    return send(response, 200, {
      negotiateVersion: 1,
      connectionId: randomBytes(16).toString('base64url'),
      connectionToken: token,
      availableTransports: [{ transport: 'LongPolling', transferFormats: ['Text', 'Binary'] }],
    })
  }

  if (url.pathname === hub) {
    const connection = connections.get(url.searchParams.get('id'))
    if (!connection) return send(response, 404)
    if (!tickets.has(bearer(request) || url.searchParams.get('access_token'))) return send(response, 401)
    if (request.method === 'GET') {
      if (!connection.open) return send(response, 204)
      if (!connection.ping) {
        // The first poll answers at once; then the server pings well inside the client's 30 s timeout.
        connection.ping = setInterval(() => enqueue(connection, { type: 6 }), 5_000)
        return send(response, 200, '', 'text/plain')
      }
      connection.poll = response
      return flush(connection)
    }
    if (request.method === 'POST') {
      handleMessages(connection, await readBody(request))
      return send(response, 200, '', 'text/plain')
    }
    if (request.method === 'DELETE') {
      close(connection)
      return send(response, 202, '', 'text/plain')
    }
  }

  send(response, 404, { status: 404, code: 'not_found' })
}).listen(port, '127.0.0.1')
