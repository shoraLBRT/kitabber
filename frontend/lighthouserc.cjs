// Lighthouse CI (E17-04, ADR-0261): the performance budget of the home page and of a post page, measured on the
// production build against the e2e fakes (perf/serve.mjs). Lighthouse's mobile run: a phone screen, slow 4G and a 4×
// slower CPU — the conditions of spec section 6 (LCP up to 2.5 s, INP up to 200 ms on mobile 4G). The throttling is
// applied in Chrome (`devtools`), not simulated: the simulation, fed by a local server that answers in a millisecond,
// counts every request made before the first paint as blocking it. INP needs a real reader's input, so the lab
// stand-in is Total Blocking Time (Lighthouse's advice), held to the target of 200 ms: the hydration is split into short
// tasks (#689, ADR-0264).
// Each page is measured three times and the median run is asserted. verify.ps1 runs it in part e2e-mobile-2:
// `pnpm run perf`.
const { existsSync } = require('node:fs')
const path = require('node:path')

// Playwright's Chromium: the full browser when installed, else the headless shell verify.ps1 installs
// (`playwright install chromium --only-shell`).
function chromePath() {
  const full = require('@playwright/test').chromium.executablePath()
  if (existsSync(full)) return full
  const revision = path.dirname(path.dirname(full))
  const shell = revision.replace(/chromium-(\d+)$/, 'chromium_headless_shell-$1')
  const candidates = [
    path.join(shell, 'chrome-headless-shell-win64', 'chrome-headless-shell.exe'),
    path.join(shell, 'chrome-headless-shell-linux64', 'chrome-headless-shell'),
    path.join(shell, 'chrome-headless-shell-mac-arm64', 'chrome-headless-shell'),
    path.join(shell, 'chrome-headless-shell-mac-x64', 'chrome-headless-shell'),
  ]
  const found = candidates.find((candidate) => existsSync(candidate))
  if (!found)
    throw new Error(`no Playwright Chromium: run pnpm exec playwright install chromium --only-shell`)
  return found
}

const site = 'http://127.0.0.1:3200'

module.exports = {
  ci: {
    collect: {
      startServerCommand: 'node perf/serve.mjs',
      startServerReadyPattern: 'perf stack ready',
      startServerReadyTimeout: 90_000,
      url: [`${site}/`, `${site}/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir`],
      numberOfRuns: 3,
      chromePath: chromePath(),
      settings: {
        chromeFlags: '--no-sandbox --disable-dev-shm-usage',
        onlyCategories: ['performance'],
        throttlingMethod: 'devtools',
      },
    },
    assert: {
      aggregationMethod: 'median-run',
      assertions: {
        'largest-contentful-paint': ['error', { maxNumericValue: 2500 }],
        'cumulative-layout-shift': ['error', { maxNumericValue: 0.1 }],
        // Today 30–170 ms per run on both pages, medians 50–90 ms (200–370 ms before #689).
        'total-blocking-time': ['error', { maxNumericValue: 200 }],
        // What a reader downloads (compressed): today about 410 KB on both pages.
        'total-byte-weight': ['error', { maxNumericValue: 500 * 1024 }],
      },
    },
    upload: {
      target: 'filesystem',
      outputDir: '../artifacts/test-results/lighthouse',
    },
  },
}
