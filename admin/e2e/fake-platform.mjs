// A fake of the platform for the admin panel's e2e tests (docs/TESTING.md: external services only as fakes). It stands
// for the OpenID Connect provider (ADR-0018) and the few API endpoints of the shell (#160, ADR-0170), with the real
// provider's rules for the client `admin`: its redirect address only, PKCE with S256 only, a code once and only with
// its verifier, rotated refresh tokens, and no code for an account below moderator (`access_denied`). The person
// "signs in" by reaching the authorization endpoint as the role of the `fake_role` cookie (moderator by default).
// The review queue and the antispam lists (#537) change: each sign-in gets its own copy of them, so the tests and the
// two profiles never see each other's decisions.
// `vite preview` forwards the panel's same-origin calls here, as Caddy forwards them to the API on the stand; the
// panel navigates to this origin to sign in and out, as it navigates to the site's. GET /__log tells a test what happened.
import { createHash, randomBytes, randomUUID } from 'node:crypto'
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
  'accounts.view',
]
const accounts = {
  user: { id: '0195f3a0-0000-7000-8000-0000000000a1', roles: [], permissions: userRights },
  moderator: {
    id: '0195f3a0-0000-7000-8000-0000000000a2',
    roles: ['moderator'],
    permissions: moderatorRights,
  },
  // The editorial staff (#183, ADR-0194): a moderator's rights and the editor's own.
  editor: {
    id: '0195f3a0-0000-7000-8000-0000000000a4',
    roles: ['moderator', 'editor'],
    permissions: [...moderatorRights, 'editorial.publish', 'home.pin'],
  },
  admin: {
    id: '0195f3a0-0000-7000-8000-0000000000a3',
    roles: ['admin'],
    permissions: [
      ...moderatorRights,
      'messages.ban',
      'editorial.publish',
      'home.pin',
      'roles.manage',
      'audit.read',
      'accounts.private.view',
      'antispam.manage',
      'topics.manage',
      'dictionaries.manage',
      'achievements.manage',
      'settings.manage',
      'posts.legal.block',
      'metrics.view',
      'blogs.verify',
    ],
  },
}
// The moderators' journal (#177): sixty lines, so the panel reads it in two pages; the newest is a lift of a ban by the
// admin, the oldest an unpublishing by the moderator.
const journal = Array.from({ length: 60 }, (_, i) => {
  const id = 60 - i
  const newest = id === 60
  return {
    id,
    at: new Date(Date.UTC(2026, 10, 30, 9, 15) - i * 3_600_000).toISOString(),
    actorAccountId: newest ? accounts.admin.id : accounts.moderator.id,
    action: newest ? 'lifted' : 'applied',
    kind: newest ? 'ban_general' : 'unpublishing',
    postId: newest ? null : '0195f3a0-0000-7000-8000-00000000b001',
    authorAccountId: accounts.user.id,
    reason: newest ? null : 'spam',
    note: null,
    sanctionId: '0195f3a0-0000-7000-8000-00000000c001',
    until: null,
    topicId: null,
  }
})
// The account the users section shows (#167): its card never changes, so the two profiles may run side by side.
const member = {
  id: accounts.user.id,
  createdAt: '2026-11-01T10:00:00Z',
  status: 'active',
  roles: [],
  profile: {
    blogId: accounts.user.id,
    name: 'Алиса Ромашкина',
    nickname: 'alice',
    avatarSources: [],
    verified: false,
  },
}
const memberCard = {
  ...member,
  bans: [],
  sanctions: [
    {
      id: 9,
      at: '2026-11-20T12:00:00Z',
      actorAccountId: accounts.moderator.id,
      action: 'applied',
      kind: 'unpublishing',
      postId: '0195f3a0-0000-7000-8000-00000000b001',
      authorAccountId: accounts.user.id,
      reason: 'spam',
      note: 'Реклама',
      sanctionId: '0195f3a0-0000-7000-8000-00000000c002',
      until: null,
    },
  ],
  roleHistory: [],
}
// The review queue of a fresh sign-in (#537): a post and a comment held by the antispam, the post's text with markup
// that must stay text, and enough items of filler for a second page (the panel asks for 20 a page).
const post = '0195f3a0-0000-7000-8000-00000000b010'
// The re-encoded copy of a held image the API sends (E15-19): a data: address, the only image origin besides the panel.
const pixel =
  'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=='
function freshQueue() {
  const at = (minute) => `2026-11-30T08:${String(minute).padStart(2, '0')}:00Z`
  const item = (n, fields) => ({
    id: `0195f3a0-0000-7000-8000-0000000d${String(n).padStart(4, '0')}`,
    contentKind: 'comment',
    contentId: `0195f3a0-0000-7000-8000-0000000e${String(n).padStart(4, '0')}`,
    postId: post,
    authorAccountId: accounts.user.id,
    excerpt: `Подпишитесь на канал ${n}`,
    reasons: ['duplicate: 3 authors'],
    held: true,
    status: 'pending',
    createdAt: at(n),
    decidedBy: null,
    decidedAt: null,
    ...fields,
  })
  return [
    item(0, {
      contentKind: 'post',
      contentId: post,
      excerpt: 'Лучшее казино <img src=x onerror="window.__xss=1"> заходите',
      reasons: ['stop_word: казино'],
    }),
    // Flagged (#540): the guest comment is visible meanwhile, so it is deleted or approved, never hidden.
    item(1, {
      excerpt: 'Гостевой отзыв',
      authorAccountId: '00000000-0000-0000-0000-000000000000',
      held: false,
    }),
    // The first post of a new account (E15-09, ADR-0188) waits premoderated among the others.
    ...Array.from({ length: 19 }, (_, n) =>
      n === 3
        ? item(5, {
            contentKind: 'post',
            contentId: post,
            excerpt: 'Первый пост нового автора',
            reasons: ['premoderation'],
          })
        : item(n + 2),
    ),
    // An image the classifier held (E15-19): it belongs to no post, and it is approved or deleted, never hidden.
    item(21, {
      contentKind: 'image',
      postId: '00000000-0000-0000-0000-000000000000',
      excerpt: 'Изображение, оценка риска 0,93',
      reasons: ['image_risk'],
    }),
  ]
}

// The lists of a fresh sign-in (#537, ADR-0172): an entry in the stop phrases, built-in shorteners, actions by default.
// The topics and the set of reactions of a fresh sign-in (#168): each sign-in edits its own.
function freshTopics() {
  const topic = (n, name, nickname, subscriberCount) => ({
    id: `0195f3a0-0000-7000-8000-00000000d00${n}`,
    name,
    nickname,
    description: null,
    owner: {
      accountId: accounts.user.id,
      blogId: accounts.user.id,
      name: 'Алиса Ромашкина',
      nickname: 'alice',
    },
    hidden: false,
    mergedIntoId: null,
    subscriberCount,
    createdAt: `2026-11-0${n}T10:00:00Z`,
  })
  return [topic(3, 'Котики', 'cats', 4), topic(2, 'Животные', 'animals', 10), topic(1, 'Кино', 'kino', 7)]
}

function freshReactions() {
  return [
    ['like', 'Нравится'],
    ['heart', 'Тепло'],
    ['smile', 'Улыбка'],
  ].map(([code, title], i) => ({ code, title, position: i + 1, enabled: true, hasPicture: true }))
}

// The stop list of topic names of a fresh sign-in (#544): the first values of the setting, by the alphabet.
function freshStopWords() {
  return ['admin', 'официальн'].map((word) => ({ word, addedAt: '2026-12-01T10:00:00Z' }))
}

// The rules of the achievements (#686, ADR-0260): two of the starter set.
function freshAchievements() {
  return [
    ['first-post', 'Первая статья', 'Опубликовал первый пост.', 1, 10],
    ['posts-10', 'Серия публикаций', 'Опубликовал 10 постов.', 10, 20],
  ].map(([key, title, description, threshold, position]) => ({
    key,
    title,
    description,
    metric: 'posts_published',
    threshold,
    position,
    enabled: true,
  }))
}

// The static pages (#169, ADR-0178): the four of the Pages module's catalog, none with a saved text yet.
function freshPages() {
  return [
    ['about', 'О проекте'],
    ['rules', 'Правила'],
    ['privacy', 'Политика конфиденциальности'],
    ['recommendations', 'Правила рекомендаций'],
  ].map(([slug, title]) => ({ slug, title, revisions: [] }))
}

const pagePlaceholder = 'Текст этой страницы ещё готовится.'

function pageView(page) {
  const last = page.revisions.at(-1)
  return last
    ? {
        slug: page.slug,
        title: last.title,
        body: last.body,
        revision: last.number,
        updatedAt: last.editedAt,
        placeholder: false,
      }
    : {
        slug: page.slug,
        title: page.title,
        body: pagePlaceholder,
        revision: 0,
        updatedAt: null,
        placeholder: true,
      }
}

// «Страницы» (#169, ADR-0178) with the real API's rights: settings.manage for the admin's calls; the page itself is
// open to anyone. Answers whether it handled the request.
function staticPages(request, url, response, who) {
  const path = url.pathname
  const open = path.match(/^\/api\/v1\/pages\/(\w+)$/)
  const admin = path.match(/^\/api\/v1\/admin\/pages(?:\/(\w+)(\/revisions)?)?$/)
  if (!open && !admin) return false
  const pages = who.state.pages
  const page = pages.find((p) => p.slug === (open ?? admin)[1])
  if (open) {
    if (page) json(response, 200, pageView(page))
    else json(response, 404, { status: 404, code: 'pages.not_found' })
    return true
  }
  if (!who.permissions.includes('settings.manage')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  if (!admin[1]) {
    json(
      response,
      200,
      pages.map((p) => {
        const view = pageView(p)
        const last = p.revisions.at(-1)
        return {
          slug: p.slug,
          title: view.title,
          revision: view.revision,
          updatedAt: view.updatedAt,
          updatedBy: last?.editedBy ?? null,
        }
      }),
    )
    return true
  }
  if (!page) {
    json(response, 404, { status: 404, code: 'pages.not_found' })
    return true
  }
  if (admin[2]) {
    json(response, 200, [...page.revisions].reverse())
    return true
  }
  body(request, ({ title, body: text, revision }) => {
    if (revision !== page.revisions.length) {
      return json(response, 409, { status: 409, code: 'pages.revision_conflict' })
    }
    page.revisions.push({
      number: revision + 1,
      title: String(title).trim(),
      body: String(text).trim(),
      editedAt: '2026-11-30T09:15:00Z',
      editedBy: who.id,
    })
    log.topicChanges.push({ by: who.id, page: page.slug })
    json(response, 200, pageView(page))
  })
  return true
}

// The appeals that wait for the signed-in moderator (#180, ADR-0192): one of a post unpublished for spam, one of a ban.
// A decision takes the appeal off the list and is a line of the journal; that the moderator who decided does not see
// the appeal, and what the outcome lifts, is the backend's (AppealApiTests).
const freshAppeals = () => [
  {
    id: '0195f3a0-0000-7000-8000-00000000ae01',
    subject: 'sanction',
    subjectId: '0195f3a0-0000-7000-8000-00000000ac01',
    kind: 'unpublishing',
    postId: '0195f3a0-0000-7000-8000-00000000ab01',
    reason: 'spam',
    authorAccountId: accounts.user.id,
    text: 'Это обзор, а не реклама',
    filedAt: '2026-12-04T08:00:00Z',
    outcome: null,
    answer: null,
    decidedAt: null,
    note: 'Реклама',
    until: null,
  },
  {
    id: '0195f3a0-0000-7000-8000-00000000ae02',
    subject: 'ban',
    subjectId: '0195f3a0-0000-7000-8000-00000000ac02',
    kind: 'general',
    postId: null,
    reason: 'abuse',
    authorAccountId: accounts.user.id,
    text: 'Я никого не оскорблял',
    filedAt: '2026-12-04T08:30:00Z',
    outcome: null,
    answer: null,
    decidedAt: null,
    note: null,
    until: null,
  },
]

function appeals(request, url, response, who) {
  const path = url.pathname
  const one = path.match(/^\/api\/v1\/moderation\/appeals\/([^/]+)\/decision$/)
  if (path !== '/api/v1/moderation/appeals' && !one) return false
  if (!who.permissions.includes('reports.handle')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const { appeals: waiting, journal: lines } = who.state
  if (!one) {
    json(response, 200, waiting)
    return true
  }
  body(request, ({ outcome, answer }) => {
    const index = waiting.findIndex((a) => a.id === one[1])
    if (index < 0) return json(response, 409, { status: 409, code: 'moderation.appeal_already_decided' })
    const [appeal] = waiting.splice(index, 1)
    lines.unshift({
      id: 1000 + lines.length,
      at: '2026-12-04T09:15:00Z',
      actorAccountId: who.id,
      action: outcome === 'overturned' ? 'approved' : 'rejected',
      kind: 'appeal',
      postId: appeal.postId,
      authorAccountId: appeal.authorAccountId,
      reason: appeal.reason,
      note: answer ?? null,
      sanctionId: appeal.subjectId,
      until: null,
      topicId: null,
      authority: null,
      document: null,
    })
    json(response, 200, { ...appeal, outcome, answer: answer ?? null, decidedAt: '2026-12-04T09:15:00Z' })
  })
  return true
}

// The posts blocked on a request of an authority (#179, ADR-0191): each block and lift is a line of the journal.
function legalBlocks(request, url, response, who) {
  const path = url.pathname
  const one = path.match(/^\/api\/v1\/moderation\/posts\/([^/]+)\/legal-block$/)
  if (path !== '/api/v1/moderation/legal-blocks' && !one) return false
  if (!who.permissions.includes('posts.legal.block')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const { legalBlocks: blocks, journal: lines } = who.state
  const line = (action, block) =>
    lines.unshift({
      id: 1000 + lines.length,
      at: '2026-12-04T09:15:00Z',
      actorAccountId: who.id,
      action,
      kind: 'legal_block',
      postId: block.postId,
      authorAccountId: accounts.user.id,
      reason: action === 'applied' ? 'illegal' : null,
      note: action === 'applied' ? block.note : null,
      sanctionId: block.id,
      until: null,
      topicId: null,
      authority: action === 'applied' ? block.authority : null,
      document: action === 'applied' ? block.document : null,
    })
  if (!one) {
    json(response, 200, blocks)
    return true
  }
  const postId = one[1]
  const index = blocks.findIndex((b) => b.postId === postId)
  if (request.method === 'DELETE') {
    if (index < 0) return (json(response, 404, { status: 404, code: 'moderation.not_applied' }), true)
    line('lifted', blocks[index])
    blocks.splice(index, 1)
    response.writeHead(204)
    response.end()
    return true
  }
  body(request, ({ authority, document, note }) => {
    if (index >= 0) return json(response, 409, { status: 409, code: 'moderation.already_applied' })
    const block = {
      id: randomBytes(16)
        .toString('hex')
        .replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5'),
      postId,
      kind: 'legal_block',
      reason: 'illegal',
      note: note ?? null,
      appliedBy: who.id,
      appliedAt: '2026-12-04T09:15:00Z',
      fromBlogId: null,
      authority,
      document,
    }
    blocks.unshift(block)
    line('applied', block)
    json(response, 201, block)
  })
  return true
}

// The materials of the platform and the pin on the main feeds (#183, ADR-0194), as the real API answers them: every
// change is a line of the journal; a new pin replaces the previous one; the list gives the pinned post first.
function editorial(request, url, response, who) {
  const path = url.pathname
  const one = path.match(/^\/api\/v1\/moderation\/posts\/([^/]+)\/(editorial|home-pin)$/)
  if (path !== '/api/v1/moderation/editorial' && !one) return false
  const right = one?.[2] === 'home-pin' ? 'home.pin' : 'editorial.publish'
  if (!who.permissions.includes(right)) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const { editorial: posts, journal: lines } = who.state
  if (!one) {
    const pinned = posts.filter((p) => p.homePinnedAt)
    const marked = posts.filter((p) => p.editorialAt && !p.homePinnedAt)
    json(response, 200, [...pinned, ...marked])
    return true
  }
  const [, postId, what] = one
  const on = request.method === 'PUT'
  const field = what === 'home-pin' ? 'homePinnedAt' : 'editorialAt'
  let post = posts.find((p) => p.id === postId)
  if (!post) {
    post = {
      id: postId,
      blogId: '0195f3a0-0000-7000-8000-00000000d001',
      authorAccountId: accounts.user.id,
      title: `Пост ${posts.length + 1}`,
      published: true,
      editorialAt: null,
      homePinnedAt: null,
    }
    posts.push(post)
  }
  if (Boolean(post[field]) !== on) {
    if (on && field === 'homePinnedAt') posts.forEach((p) => (p.homePinnedAt = null))
    post[field] = on ? '2026-12-04T09:15:00Z' : null
    lines.unshift({
      id: 1000 + lines.length,
      at: '2026-12-04T09:15:00Z',
      actorAccountId: who.id,
      action: on ? 'applied' : 'lifted',
      kind: what === 'home-pin' ? 'home_pin' : 'editorial',
      postId,
      authorAccountId: accounts.user.id,
      reason: null,
      note: null,
      sanctionId: null,
      until: null,
      topicId: null,
      authority: null,
      document: null,
    })
  }
  response.writeHead(204)
  response.end()
  return true
}

function freshLists() {
  const list = (name, action, entries = [], builtIn = []) => ({ list: name, action, entries, builtIn })
  return [
    list('stop_word', 'review', [
      {
        id: '0195f3a0-0000-7000-8000-0000000f0001',
        list: 'stop_word',
        value: 'Казино',
        normalized: 'казино',
        addedBy: accounts.admin.id,
        addedAt: '2026-11-29T10:00:00Z',
      },
    ]),
    list('spam_domain', 'reject'),
    list('shortener', 'review', [], ['bit.ly', 'clck.ru']),
    list('profanity', 'reject'),
    list('insult', 'review'),
    list('profanity_allow', null),
  ]
}

const codes = new Map() // code -> { challenge, role, state }
const refreshTokens = new Map() // token -> { role, state }
const accessTokens = new Map() // token -> { role, state }
const log = {
  signIns: [],
  refreshes: 0,
  revocations: 0,
  endSessions: [],
  roleChanges: [],
  privateViews: [],
  decisions: [],
  listChanges: [],
  topicChanges: [],
  verifications: [],
}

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
  codes.set(code, {
    challenge: q.get('code_challenge'),
    role,
    state: {
      queue: freshQueue(),
      lists: freshLists(),
      topics: freshTopics(),
      reactions: freshReactions(),
      stopWords: freshStopWords(),
      achievements: freshAchievements(),
      pages: freshPages(),
      legalBlocks: [],
      editorial: [],
      warnings: [],
      appeals: freshAppeals(),
      journal: [],
    },
  })
  back.searchParams.set('code', code)
  redirect(response, back.href)
}

function issue(response, grant) {
  const { role } = grant
  const access = randomBytes(24).toString('base64url')
  const refresh = randomBytes(24).toString('base64url')
  accessTokens.set(access, grant)
  refreshTokens.set(refresh, grant)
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
    const grant = refreshTokens.get(form.get('refresh_token') ?? '')
    refreshTokens.delete(form.get('refresh_token') ?? '')
    if (!grant) return json(response, 400, { error: 'invalid_grant' })
    log.refreshes++
    return issue(response, { role: grant.role, state: grant.state })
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
  issue(response, { role: grant.role, state: grant.state })
}

function account(request) {
  const header = request.headers.authorization ?? ''
  const grant = header.startsWith('Bearer ') ? accessTokens.get(header.slice(7)) : undefined
  return grant ? { ...accounts[grant.role], state: grant.state } : undefined
}

function body(request, handle) {
  let text = ''
  request.on('data', (chunk) => (text += chunk))
  request.on('end', () => handle(JSON.parse(text || '{}')))
}

// The platform's metrics (#188, ADR-0199), as the real API answers them: metrics.view, a period of whole UTC days from
// `from` to `to` (both inclusive, the last 30 days by default, at most 366), the totals and every day. The numbers of a
// day follow from its date, so a test knows them: registrations = day of month % 5, posts = day % 7, queued = day % 3,
// decided = day % 2; the reaction time is 1 h 30 min on average and 1 h in the median when anything was decided.
function metrics(request, url, response, who) {
  if (url.pathname !== '/api/v1/admin/metrics') return false
  if (!who.permissions.includes('metrics.view')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const dayMs = 86_400_000
  const iso = (ms) => new Date(ms).toISOString().slice(0, 10)
  const today = Date.parse(`${iso(Date.now())}T00:00:00Z`)
  const to = url.searchParams.get('to') ? Date.parse(`${url.searchParams.get('to')}T00:00:00Z`) : today
  const from = url.searchParams.get('from')
    ? Date.parse(`${url.searchParams.get('from')}T00:00:00Z`)
    : to - 29 * dayMs
  const invalid = (field, message) =>
    json(response, 400, { title: 'Validation', status: 400, errors: { [field]: [message] } })
  if (Number.isNaN(from) || Number.isNaN(to)) invalid('from', 'Неверная дата.')
  else if (from > to) invalid('from', 'Начало периода позже его конца.')
  else if ((to - from) / dayMs + 1 > 366) invalid('to', 'Период — не длиннее 366 дней.')
  else {
    const days = []
    for (let at = from; at <= to; at += dayMs) {
      const n = new Date(at).getUTCDate()
      days.push({ date: iso(at), registrations: n % 5, posts: n % 7, queued: n % 3, decided: n % 2 })
    }
    const sum = (key) => days.reduce((total, d) => total + d[key], 0)
    const decided = sum('decided')
    json(response, 200, {
      from: iso(from),
      to: iso(to),
      registrations: sum('registrations'),
      posts: sum('posts'),
      queued: sum('queued'),
      decided,
      averageDecisionSeconds: decided ? 5400 : null,
      medianDecisionSeconds: decided ? 3600 : null,
      days,
    })
  }
  return true
}

// The funnels of the metrics (E17-09, ADR-0268), as the real API answers them: metrics.view, the same period as the
// metrics. Fixed numbers, so a test knows them; a period before 2026 has no steps at all.
function funnels(request, url, response, who) {
  if (url.pathname !== '/api/v1/admin/funnels') return false
  if (!who.permissions.includes('metrics.view')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const from = url.searchParams.get('from') ?? ''
  const to = url.searchParams.get('to') ?? ''
  const none = from < '2026'
  const steps = (names, counts) =>
    names.map((step, i) => ({
      step,
      attempts: none ? 0 : counts[i],
      reached: none ? 0 : counts[i] + (i ? 1 : 0),
    }))
  json(response, 200, {
    from,
    to,
    available: true,
    funnels: [
      { funnel: 'signup', steps: steps(['opened', 'code-sent', 'confirmed', 'onboarded'], [20, 10, 8, 5]) },
      { funnel: 'publishing', steps: steps(['editor-opened', 'draft-saved', 'published'], [8, 6, 2]) },
    ],
  })
  return true
}

// The moderation warnings over posts (#187, ADR-0198), as the real API answers them: posts.warn, a required explanation
// of at most 500 characters, a new text replaces the old one, every change is a line of the journal, the list newest
// first. The post «удалён» (any id ending in 0dead) is refused as a deleted post.
function warnings(request, url, response, who) {
  const path = url.pathname
  const one = path.match(/^\/api\/v1\/moderation\/posts\/([^/]+)\/warning$/)
  if (path !== '/api/v1/moderation/warnings' && !one) return false
  if (!who.permissions.includes('posts.warn')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const { warnings: posts, journal: lines } = who.state
  if (!one) {
    json(
      response,
      200,
      [...posts].sort((a, b) => b.order - a.order),
    )
    return true
  }
  const [, postId] = one
  if (postId.endsWith('0dead')) {
    json(response, 409, { status: 409, code: 'moderation.post_deleted', detail: 'The post is deleted.' })
    return true
  }
  const change = (text) => {
    const index = posts.findIndex((p) => p.id === postId)
    const current = index < 0 ? null : posts[index].warning
    if (current !== text) {
      if (text === null) posts.splice(index, 1)
      else if (index >= 0) Object.assign(posts[index], { warning: text, order: lines.length })
      else
        posts.push({
          id: postId,
          blogId: '0195f3a0-0000-7000-8000-00000000d001',
          authorAccountId: accounts.user.id,
          title: `Пост ${posts.length + 1}`,
          published: true,
          warning: text,
          warnedAt: '2026-12-04T09:15:00Z',
          order: lines.length,
        })
      lines.unshift({
        id: 1000 + lines.length,
        at: '2026-12-04T09:15:00Z',
        actorAccountId: who.id,
        action: text === null ? 'lifted' : 'applied',
        kind: 'warning',
        postId,
        authorAccountId: accounts.user.id,
        reason: null,
        note: text,
        sanctionId: null,
        until: null,
        topicId: null,
        authority: null,
        document: null,
      })
    }
    response.writeHead(204)
    response.end()
  }
  if (request.method === 'DELETE') {
    change(null)
    return true
  }
  body(request, (input) => {
    const text = (input.text ?? '').trim()
    if (!text || text.length > 500)
      return json(response, 400, { status: 400, errors: { text: ['Напишите пояснение.'] } })
    change(text)
  })
  return true
}

// «Проверка» and «Антиспам» (#537) with the real API's rights, codes and paging: review.queue for the queue,
// antispam.manage for the lists. Answers whether it handled the request.
function antispam(request, url, response, who) {
  const reply = (status, data) => {
    if (status === 204) {
      response.writeHead(204)
      response.end()
    } else json(response, status, data)
    return true
  }
  const forbidden = () => reply(403, { title: 'Forbidden', status: 403 })
  const may = (permission) => who.permissions.includes(permission)
  const { queue, lists } = who.state
  const path = url.pathname
  if (path === '/api/v1/moderation/review' && request.method === 'GET') {
    if (!may('review.queue')) return forbidden()
    const limit = Number(url.searchParams.get('limit') ?? 20)
    const cursor = url.searchParams.get('cursor')
    const pending = queue.filter((i) => i.status === 'pending')
    const start = cursor ? pending.findIndex((i) => i.id === cursor) + 1 : 0
    const items = pending.slice(start, start + limit)
    const more = start + limit < pending.length
    return reply(200, { items, nextCursor: more ? items.at(-1).id : null })
  }
  // The pace of the queue (#162): a fixed average, so the screen reads the same in every run.
  if (path === '/api/v1/moderation/review/stats' && request.method === 'GET') {
    if (!may('review.queue')) return forbidden()
    const pending = queue.filter((i) => i.status === 'pending')
    const decided = queue.length - pending.length
    return reply(200, {
      pending: pending.length,
      oldestPendingAt: pending[0]?.createdAt ?? null,
      days: 7,
      decided,
      averageDecisionSeconds: decided ? 3900 : null,
    })
  }
  // The item card (#162): the whole text, and the author's context; a guest has none.
  const card = path.match(/^\/api\/v1\/moderation\/review\/([\w-]+)$/)
  if (card && request.method === 'GET') {
    if (!may('review.queue')) return forbidden()
    const item = queue.find((i) => i.id === card[1])
    if (!item) return reply(404, { title: 'Not Found', status: 404, code: 'moderation.review_not_found' })
    const guest = item.authorAccountId === '00000000-0000-0000-0000-000000000000'
    return reply(200, {
      item,
      text: item.contentKind === 'post' ? `${item.excerpt}\n\nПолный текст поста до конца.` : item.excerpt,
      image: item.contentKind === 'image' ? pixel : null,
      author: guest
        ? null
        : {
            id: item.authorAccountId,
            createdAt: '2026-01-10T09:00:00Z',
            profile: {
              blogId: item.authorAccountId,
              name: 'Алиса Ромашкина',
              nickname: 'alice',
              avatarSources: [],
            },
            bans: [],
            history: [],
            decisions: { approved: 2, hidden: 0, rejected: 1 },
          },
    })
  }
  const decision = path.match(/^\/api\/v1\/moderation\/review\/([\w-]+)\/(approve|hide|reject)$/)
  if (decision && request.method === 'POST') {
    if (!may('review.queue')) return forbidden()
    const item = queue.find((i) => i.id === decision[1])
    if (!item) return reply(404, { title: 'Not Found', status: 404, code: 'moderation.review_not_found' })
    if (item.status !== 'pending') {
      return reply(409, { title: 'Conflict', status: 409, code: 'moderation.review_decided' })
    }
    if (
      decision[2] === 'hide' &&
      ((item.contentKind === 'comment' && !item.held) || item.contentKind === 'image')
    ) {
      return reply(409, { title: 'Conflict', status: 409, code: 'moderation.review_not_applicable' })
    }
    item.status = { approve: 'approved', hide: 'hidden', reject: 'rejected' }[decision[2]]
    log.decisions.push({ by: who.id, item: item.id, decision: decision[2] })
    return reply(204)
  }
  if (!path.startsWith('/api/v1/moderation/antispam')) return false
  if (!may('antispam.manage')) return forbidden()
  if (path === '/api/v1/moderation/antispam' && request.method === 'GET') return reply(200, lists)
  const entries = path.match(/^\/api\/v1\/moderation\/antispam\/(\w+)\/entries(?:\/([\w-]+))?$/)
  const setting = path.match(/^\/api\/v1\/moderation\/antispam\/settings\/(\w+)$/)
  const list = lists.find((l) => l.list === (entries ?? setting)?.[1])
  if (!list) return reply(404, { title: 'Not Found', status: 404, code: 'moderation.unknown_list' })
  if (entries && request.method === 'POST') {
    body(request, ({ value }) => {
      const typed = String(value ?? '').trim()
      if (!typed) return json(response, 400, { status: 400, errors: { value: ['Введите значение.'] } })
      const normalized = typed.toLowerCase()
      if (list.entries.some((e) => e.normalized === normalized)) {
        return json(response, 409, { title: 'Conflict', status: 409, code: 'moderation.spam_entry_exists' })
      }
      const entry = {
        id: randomUUID(),
        list: list.list,
        value: typed,
        normalized,
        addedBy: who.id,
        addedAt: '2026-11-30T09:00:00Z',
      }
      list.entries.unshift(entry)
      log.listChanges.push({ by: who.id, list: list.list, added: typed })
      json(response, 201, entry)
    })
    return true
  }
  if (entries?.[2] && request.method === 'DELETE') {
    const entry = list.entries.find((e) => e.id === entries[2])
    if (!entry)
      return reply(404, { title: 'Not Found', status: 404, code: 'moderation.spam_entry_not_found' })
    list.entries = list.entries.filter((e) => e !== entry)
    log.listChanges.push({ by: who.id, list: list.list, removed: entry.value })
    return reply(204)
  }
  if (setting && request.method === 'PUT') {
    body(request, ({ action }) => {
      if (list.action === null || !['reject', 'review', 'flag'].includes(action)) {
        return json(response, 400, { status: 400, errors: { action: ['reject, review или flag.'] } })
      }
      list.action = action
      log.listChanges.push({ by: who.id, list: list.list, action })
      response.writeHead(204)
      response.end()
    })
    return true
  }
  return false
}

// «Темы» and «Справочники» (#168, ADR-0176) with the real API's rights: topics.manage for the topics,
// dictionaries.manage for the set of reactions and the stop list of topic names (#544). Answers whether it handled the request.
function topicsAndDictionaries(request, url, response, who) {
  const path = url.pathname
  const isTopics = path.startsWith('/api/v1/admin/topics')
  const isStopWords = path.startsWith('/api/v1/admin/dictionaries/topic-stop-words')
  const isDictionaries = path.startsWith('/api/v1/admin/dictionaries/reactions')
  if (!isTopics && !isDictionaries && !isStopWords) return false
  const may = (permission) => who.permissions.includes(permission)
  if (!may(isTopics ? 'topics.manage' : 'dictionaries.manage')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
    return true
  }
  const { topics, reactions, stopWords } = who.state
  if (isStopWords) {
    stopWordList(request, path, response, who, stopWords)
    return true
  }
  if (isDictionaries) {
    if (request.method === 'GET') {
      json(
        response,
        200,
        [...reactions].sort((a, b) => a.position - b.position),
      )
      return true
    }
    const entry = reactions.find((r) => r.code === path.split('/').at(-1))
    if (!entry) {
      json(response, 404, { status: 404, code: 'reactions.set_entry_not_found' })
      return true
    }
    body(request, ({ title, position, enabled }) => {
      if (!enabled && !reactions.some((r) => r !== entry && r.enabled)) {
        return json(response, 409, { status: 409, code: 'reactions.set_last_enabled' })
      }
      Object.assign(entry, {
        title: String(title).trim(),
        position: Number(position),
        enabled: Boolean(enabled),
      })
      log.topicChanges.push({ by: who.id, reaction: entry.code })
      json(response, 200, entry)
    })
    return true
  }
  if (path === '/api/v1/admin/topics' && request.method === 'GET') {
    const q = (url.searchParams.get('q') ?? '').toLowerCase()
    const items = topics.filter(
      (t) => !t.mergedIntoId && (!q || t.name.toLowerCase().includes(q) || t.nickname.includes(q)),
    )
    json(response, 200, { items, nextCursor: null })
    return true
  }
  const match = path.match(/^\/api\/v1\/admin\/topics\/([\w-]+)(?:\/(\w+))?$/)
  const topic = topics.find((t) => t.id === match?.[1])
  if (!topic) {
    json(response, 404, { status: 404, code: 'blogs.topic_not_found' })
    return true
  }
  const action = match[2]
  if (!action && request.method === 'GET') {
    json(response, 200, topic)
    return true
  }
  if (topic.mergedIntoId) {
    json(response, 409, { status: 409, code: 'blogs.topic_merged' })
    return true
  }
  body(request, (input) => {
    if (action === 'visibility') topic.hidden = Boolean(input.hidden)
    if (action === 'name') {
      const nickname = String(input.nickname ?? '').toLowerCase()
      if (topics.some((t) => t !== topic && t.nickname === nickname)) {
        return json(response, 400, {
          status: 400,
          errors: { nickname: ['Этот адрес уже занят блогом или темой.'] },
        })
      }
      Object.assign(topic, { name: String(input.name).trim(), nickname })
    }
    if (action === 'owner') {
      const nickname = String(input.nickname ?? '')
        .replace(/^@/, '')
        .toLowerCase()
      if (nickname !== 'boris') {
        return json(response, 400, { status: 400, errors: { nickname: ['Нет блога с таким никнеймом.'] } })
      }
      topic.owner = {
        accountId: accounts.moderator.id,
        blogId: accounts.moderator.id,
        name: 'Борис',
        nickname,
      }
    }
    if (action === 'merge') {
      const into = topics.find((t) => t.id === input.intoTopicId && t !== topic && !t.mergedIntoId)
      if (!into)
        return json(response, 400, { status: 400, errors: { intoTopicId: ['Укажите другую тему.'] } })
      Object.assign(topic, { mergedIntoId: into.id, hidden: true, nickname: null })
      into.subscriberCount += topic.subscriberCount
      log.topicChanges.push({ by: who.id, topic: topic.id, action })
      return json(response, 200, into)
    }
    log.topicChanges.push({ by: who.id, topic: topic.id, action })
    json(response, 200, topic)
  })
  return true
}

// The stop list of topic names (#544, ADR-0176) as the real API keeps it: words in the form they are compared in.
function stopWordList(request, path, response, who, words) {
  if (request.method === 'GET') return json(response, 200, words)
  if (request.method === 'DELETE') {
    const word = decodeURIComponent(path.split('/').at(-1))
    const index = words.findIndex((w) => w.word === word)
    if (index < 0) return json(response, 404, { status: 404, code: 'blogs.stop_word_not_found' })
    words.splice(index, 1)
    log.topicChanges.push({ by: who.id, stopWord: word, action: 'remove' })
    response.writeHead(204)
    return response.end()
  }
  body(request, (input) => {
    const word = String(input.word ?? '')
      .trim()
      .toLowerCase()
      .replaceAll('ё', 'е')
    if (words.some((w) => w.word === word))
      return json(response, 409, { status: 409, code: 'blogs.stop_word_exists' })
    const entry = { word, addedAt: '2026-12-24T10:00:00Z' }
    words.push(entry)
    log.topicChanges.push({ by: who.id, stopWord: word, action: 'add' })
    json(response, 201, entry)
  })
}

// «Ачивки» (#686, ADR-0260) with the real API's right: achievements.manage for every call. Answers whether it handled
// the request.
function achievementRules(request, url, response, who) {
  const root = '/api/v1/admin/achievements'
  if (url.pathname !== root && !url.pathname.startsWith(`${root}/`)) return false
  const rules = who.state.achievements
  if (!who.permissions.includes('achievements.manage')) {
    json(response, 403, { title: 'Forbidden', status: 403 })
  } else if (request.method === 'GET') {
    json(
      response,
      200,
      [...rules].sort((a, b) => a.position - b.position),
    )
  } else if (request.method === 'POST') {
    body(request, (rule) => {
      if (rules.some((r) => r.key === rule.key)) {
        return json(response, 409, { status: 409, code: 'achievements.key_taken' })
      }
      rules.push(rule)
      json(response, 201, rule)
    })
  } else {
    const rule = rules.find((r) => r.key === url.pathname.slice(root.length + 1))
    if (rule) body(request, (edit) => json(response, 200, Object.assign(rule, edit)))
    else json(response, 404, { status: 404, code: 'achievements.rule_not_found' })
  }
  return true
}

// The users section (#167, ADR-0174) with the real API's rights: accounts.view for the list and the card, roles.manage
// for roles, accounts.private.view (and a reason) for personal data. Answers whether it handled the request.
function users(request, url, response, who) {
  const reply = (status, body) => {
    json(response, status, body)
    return true
  }
  const forbidden = () => reply(403, { title: 'Forbidden', status: 403 })
  const may = (permission) => who.permissions.includes(permission)
  const path = url.pathname
  if (path === '/api/v1/admin/accounts') {
    if (!may('accounts.view')) return forbidden()
    const q = (url.searchParams.get('q') ?? '').toLowerCase()
    const found = !q || 'alice алиса ромашкина'.includes(q.replace(/^@/, ''))
    return reply(200, { items: found ? [{ ...member, bans: [] }] : [], nextCursor: null })
  }
  if (path === `/api/v1/admin/accounts/${member.id}`) {
    return may('accounts.view') ? reply(200, memberCard) : forbidden()
  }
  if (path === `/api/v1/admin/accounts/${member.id}/private` && request.method === 'POST') {
    if (!may('accounts.private.view')) return forbidden()
    let body = ''
    request.on('data', (chunk) => (body += chunk))
    request.on('end', () => {
      const reason = (JSON.parse(body || '{}').reason ?? '').trim()
      if (reason.length < 5) return json(response, 400, { title: 'Validation failed', status: 400 })
      log.privateViews.push({ by: who.id, account: member.id, reason })
      json(response, 200, {
        accountId: member.id,
        email: 'alice@example.com',
        emailConfirmedAt: '2026-11-01T10:05:00Z',
        hasPassword: false,
        signInMethods: [{ method: 'email', title: 'Почта', since: null }],
        devices: [],
        signIns: [
          {
            at: '2026-12-10T09:30:00Z',
            event: 'password',
            provider: null,
            succeeded: false,
            network: '203.0.113.7',
            device: 'Firefox, Linux',
            userAgent: null,
          },
        ],
      })
    })
    return true
  }
  // The mark of authenticity of the blog (#242, ADR-0259) under blogs.verify; the answer is the mark now, while the
  // card itself stays the same, so both profiles may run side by side.
  if (path === `/api/v1/admin/blogs/${member.profile.blogId}/verification` && request.method === 'PUT') {
    if (!may('blogs.verify')) return forbidden()
    let body = ''
    request.on('data', (chunk) => (body += chunk))
    request.on('end', () => {
      const { verified, note } = JSON.parse(body || '{}')
      log.verifications.push({ by: who.id, blog: member.profile.blogId, verified, note })
      json(response, 200, {
        blogId: member.profile.blogId,
        verified,
        verifiedAt: verified ? '2026-12-10T10:00:00Z' : null,
      })
    })
    return true
  }
  const role = path.match(/^\/api\/v1\/admin\/roles\/(\w+)\/accounts\/([\w-]+)$/)
  if (role) {
    if (!may('roles.manage')) return forbidden()
    log.roleChanges.push({ method: request.method, role: role[1], account: role[2] })
    response.writeHead(204)
    response.end()
    return true
  }
  if (path === '/api/v1/moderation/reasons') {
    return reply(200, [{ code: 'spam', title: 'Спам и обман' }])
  }
  return false
}

function api(request, url, response) {
  const who = account(request)
  if (!who) return json(response, 401, { title: 'Unauthorized', status: 401 })
  if (url.pathname === '/api/v1/account/roles') {
    return json(response, 200, { roles: who.roles, permissions: who.permissions })
  }
  if (users(request, url, response, who)) return
  if (antispam(request, url, response, who)) return
  if (topicsAndDictionaries(request, url, response, who)) return
  if (achievementRules(request, url, response, who)) return
  if (staticPages(request, url, response, who)) return
  if (legalBlocks(request, url, response, who)) return
  if (editorial(request, url, response, who)) return
  if (warnings(request, url, response, who)) return
  if (metrics(request, url, response, who)) return
  if (funnels(request, url, response, who)) return
  if (appeals(request, url, response, who)) return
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
    if (request.method !== 'GET') return json(response, 405, { title: 'Method Not Allowed', status: 405 })
    // The journal (#177): its filters and pages as the API reads them, newest first.
    const q = url.searchParams
    const action = q.get('action')
    if (action && !['applied', 'lifted', 'approved', 'rejected', 'hidden'].includes(action)) {
      return json(response, 400, {
        title: 'Bad Request',
        status: 400,
        errors: { action: ['Неизвестное действие.'] },
      })
    }
    const lines = [...who.state.journal, ...journal]
      .filter((l) => !action || l.action === action)
      .filter((l) => !q.get('kind') || l.kind === q.get('kind'))
      .filter((l) => !q.get('actorId') || l.actorAccountId === q.get('actorId'))
      .filter((l) => !q.get('before') || l.id < Number(q.get('before')))
      .filter((l) => !q.get('from') || l.at >= new Date(q.get('from')).toISOString())
      .filter((l) => !q.get('to') || l.at < new Date(q.get('to')).toISOString())
    return json(response, 200, lines.slice(0, Number(q.get('limit') ?? 50)))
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
