// The stack Lighthouse CI measures (E17-04, ADR-0261): the site in its production build (`pnpm build`) against the fake
// API and the fake OpenID Connect provider of the e2e tests — the same fakes, on their own ports so a running e2e stack
// does not clash. In front of the site stands what Caddy is in production (deploy/compose.stage.yaml, `encode`): a
// proxy that compresses the answers, so the budget measures the bytes a reader downloads. Caddy also speaks HTTP/2;
// this proxy speaks HTTP/1.1, so the measurement is a little stricter than production. lighthouserc.cjs starts this
// script and waits for the line «perf stack ready».
import { spawn } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import http from 'node:http'
import zlib from 'node:zlib'

const port = 3200
const providerPort = 3201
const apiPort = 3202
const sitePort = 3203

const children = []

function start(script, env) {
  const child = spawn(process.execPath, [script], {
    env: { ...process.env, ...env },
    stdio: ['ignore', 'ignore', 'inherit'],
  })
  child.on('exit', (code) => {
    if (code && !stopping) {
      console.error(`${script} exited with code ${code}`)
      stop(1)
    }
  })
  children.push(child)
}

let stopping = false
function stop(code = 0) {
  stopping = true
  for (const child of children) child.kill()
  process.exit(code)
}
process.on('SIGINT', () => stop())
process.on('SIGTERM', () => stop())

async function waitFor(url) {
  const deadline = Date.now() + 60_000
  while (Date.now() < deadline) {
    try {
      await fetch(url)
      return
    } catch {
      await new Promise((resolve) => setTimeout(resolve, 250))
    }
  }
  console.error(`${url} did not answer in 60 s`)
  stop(1)
}

start('e2e/fake-api.mjs', { FAKE_API_PORT: String(apiPort) })
start('e2e/fake-oidc-provider.mjs', {
  FAKE_OIDC_PORT: String(providerPort),
  FAKE_OIDC_REDIRECT_URI: `http://127.0.0.1:${port}/auth/callback`,
})
await waitFor(`http://127.0.0.1:${apiPort}/`)
await waitFor(`http://127.0.0.1:${providerPort}/`)
start('.output/server/index.mjs', {
  PORT: String(sitePort),
  HOST: '127.0.0.1',
  NITRO_PORT: String(sitePort),
  NITRO_HOST: '127.0.0.1',
  NUXT_OIDC_ISSUER: `http://127.0.0.1:${providerPort}/`,
  NUXT_OIDC_REDIRECT_URI: `http://127.0.0.1:${port}/auth/callback`,
  NUXT_SESSION_PASSWORD: randomBytes(32).toString('base64url'),
  NUXT_API_BASE: `http://127.0.0.1:${apiPort}`,
  NUXT_PUBLIC_API_BASE: `http://127.0.0.1:${apiPort}`,
  NUXT_PUBLIC_SITE_URL: `http://127.0.0.1:${port}`,
})
await waitFor(`http://127.0.0.1:${sitePort}/`)

// The edge: gzip for text answers the browser accepts compressed, as Caddy's `encode`.
const compressible = /^(text\/|application\/(javascript|json|manifest\+json|xml)|image\/svg\+xml)/
http
  .createServer((request, response) => {
    const upstream = http.request(
      {
        host: '127.0.0.1',
        port: sitePort,
        path: request.url,
        method: request.method,
        headers: request.headers,
      },
      (answer) => {
        const type = answer.headers['content-type'] ?? ''
        const gzip =
          /\bgzip\b/.test(request.headers['accept-encoding'] ?? '') &&
          !answer.headers['content-encoding'] &&
          compressible.test(type)
        if (!gzip) {
          response.writeHead(answer.statusCode ?? 502, answer.headers)
          answer.pipe(response)
          return
        }
        const headers = { ...answer.headers, 'content-encoding': 'gzip', vary: 'Accept-Encoding' }
        delete headers['content-length']
        response.writeHead(answer.statusCode ?? 502, headers)
        answer.pipe(zlib.createGzip()).pipe(response)
      },
    )
    upstream.on('error', () => {
      response.writeHead(502)
      response.end()
    })
    request.pipe(upstream)
  })
  .listen(port, '127.0.0.1')
await waitFor(`http://127.0.0.1:${port}/`)
console.log('perf stack ready')
