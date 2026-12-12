// The load test of the hot read paths (E17-05, #245, docs/LOAD_TESTING.md). Run it with scripts/load-test.ps1, which
// starts k6 from a pinned image; this file only reads its settings from the environment:
//   BASE_URL     the stand: the site behind Caddy (http://caddy, https://stage.example) or the API alone (http://host:5103)
//   HOST_HEADER  the Host header to send, when BASE_URL is an address and Caddy picks the site by name
//   PROFILE      smoke (a few requests a second for a short while, CI) or full (the target rate of spec section 6)
//   RATE         full: the peak rate in requests per second (default 500, spec section 6)
//   DURATION     full: how long the peak is held (default 5m)
//   PAGES        0 leaves out the server-rendered pages (a stand without the site)
//   SUMMARY      where the JSON summary is written (default /out/summary.json)
// Every iteration is one request, chosen by weight, so the iteration rate is the request rate.
import http from 'k6/http';
import { check } from 'k6';
import { Rate } from 'k6/metrics';

const base = (__ENV.BASE_URL || 'http://localhost:5103').replace(/\/+$/, '');
const hostHeader = __ENV.HOST_HEADER || '';
const profile = __ENV.PROFILE || 'smoke';
const rate = Number(__ENV.RATE || 500);
const duration = __ENV.DURATION || '5m';
const pages = __ENV.PAGES !== '0';
const summaryPath = __ENV.SUMMARY || '/out/summary.json';

if (!['smoke', 'full'].includes(profile)) throw new Error(`PROFILE must be smoke or full, not ${profile}`);
if (!(rate > 0)) throw new Error(`RATE must be a positive number, not ${__ENV.RATE}`);

// The search suggestions are limited per address (ADR-0097): from one load generator a 429 is the limit working, not
// a failure. Its share is reported on its own.
const searchLimited = new Rate('search_limited');
// The general limit of the API (ADR-0016, 300 requests a minute per address by default) stops one load generator in
// seconds: raise it on the stand for the run (docs/LOAD_TESTING.md). This share tells a limited run from a slow one.
const rateLimited = new Rate('rate_limited');

// The hot paths and their shares of the traffic: mostly guests reading feeds and posts (spec section 6).
const paths = [
  { name: 'feed_fresh', weight: 25, kind: 'feed' },
  { name: 'feed_popular', weight: 20, kind: 'feed' },
  { name: 'feed_top', weight: 5, kind: 'feed' },
  { name: 'post', weight: 20, kind: 'api' },
  { name: 'comments', weight: 15, kind: 'api' },
  { name: 'search', weight: 5, kind: 'api' },
  { name: 'page_home', weight: 5, kind: 'page' },
  { name: 'page_post', weight: 5, kind: 'page' },
].filter((p) => pages || p.kind !== 'page');
const totalWeight = paths.reduce((sum, p) => sum + p.weight, 0);

const smoke = profile === 'smoke';
// A bound that always holds, only so that k6 keeps each path's and kind's own timings for the summary.
const perPath = Object.fromEntries(paths.map((p) => [`http_req_duration{name:${p.name}}`, ['max>=0']]));
const perKind = Object.fromEntries([...new Set(paths.map((p) => p.kind))].map((k) => [`http_req_duration{kind:${k}}`, ['max>=0']]));
export const options = {
  scenarios: {
    readers: smoke
      ? { executor: 'constant-arrival-rate', rate: 10, timeUnit: '1s', duration: '20s', preAllocatedVUs: 10, maxVUs: 50 }
      : {
          executor: 'ramping-arrival-rate',
          startRate: Math.max(1, Math.round(rate / 10)),
          timeUnit: '1s',
          preAllocatedVUs: Math.min(200, rate),
          maxVUs: Math.max(200, rate * 2),
          stages: [
            { target: rate, duration: '1m' },
            { target: rate, duration },
            { target: 0, duration: '15s' },
          ],
        },
  },
  // The feed's 200 ms at the 95th percentile is the requirement (spec section 6); the rest are this project's own
  // limits until the spec has numbers for them. Smoke runs on a CI runner next to the whole stand, so it checks only
  // that the paths answer, with a loose bound.
  thresholds: smoke
    ? {
        ...perKind,
        ...perPath,
        http_req_failed: ['rate<0.01'],
        checks: ['rate>0.99'],
        'http_req_duration{kind:feed}': ['max>=0', 'p(95)<2000'],
      }
    : {
        ...perPath,
        http_req_failed: ['rate<0.01'],
        checks: ['rate>0.99'],
        'http_req_duration{kind:feed}': ['p(95)<200'],
        'http_req_duration{kind:api}': ['p(95)<300'],
        ...(pages ? { 'http_req_duration{kind:page}': ['p(95)<1000'] } : {}),
        // Requests the generator could not start in time: the stand did not keep the rate.
        dropped_iterations: [`count<${Math.ceil(rate * 2)}`],
      },
  summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

function params(name, kind, extra = {}) {
  return {
    headers: hostHeader ? { Host: hostHeader } : {},
    tags: { name, kind },
    redirects: 0,
    ...extra,
  };
}

// The posts to read: the first pages of the fresh feed, found once before the run.
export function setup() {
  const posts = [];
  let cursor = '';
  for (let page = 0; page < 5; page += 1) {
    const res = http.get(`${base}/api/v1/feeds/fresh?limit=50${cursor}`, params('setup', 'setup'));
    if (res.status !== 200) throw new Error(`the fresh feed answered ${res.status} at ${base}: is the stand up?`);
    const body = res.json();
    for (const item of body.items || []) posts.push({ id: item.post.id, blog: item.author ? item.author.id : null });
    if (!body.nextCursor) break;
    cursor = `&cursor=${encodeURIComponent(body.nextCursor)}`;
  }
  return { posts };
}

const words = ['игр', 'кино', 'новост', 'музык', 'книг', 'код', 'спорт', 'наук'];
const pick = (list) => list[Math.floor(Math.random() * list.length)];

function choose() {
  let roll = Math.random() * totalWeight;
  for (const p of paths) {
    roll -= p.weight;
    if (roll < 0) return p;
  }
  return paths[0];
}

export default function (data) {
  let p = choose();
  // A stand without posts (the CI smoke) still answers the feeds; posts and comments then have nothing to read.
  if (!data.posts.length && ['post', 'comments', 'page_post'].includes(p.name)) p = paths[0];
  const found = data.posts.length ? pick(data.posts) : null;
  const post = found ? found.id : null;
  let res;
  switch (p.name) {
    case 'feed_fresh':
      res = http.get(`${base}/api/v1/feeds/fresh`, params(p.name, p.kind));
      break;
    case 'feed_popular':
      res = http.get(`${base}/api/v1/feeds/popular`, params(p.name, p.kind));
      break;
    case 'feed_top':
      res = http.get(`${base}/api/v1/feeds/top/week`, params(p.name, p.kind));
      break;
    case 'post':
      res = http.get(`${base}/api/v1/posts/${post}`, params(p.name, p.kind));
      break;
    case 'comments':
      res = http.get(`${base}/api/v1/posts/${post}/comments`, params(p.name, p.kind));
      break;
    case 'search': {
      const q = encodeURIComponent(pick(words));
      res = http.get(
        `${base}/api/v1/search/suggestions?q=${q}`,
        params(p.name, p.kind, { responseCallback: http.expectedStatuses(200, 429) }),
      );
      searchLimited.add(res.status === 429);
      check(res, { 'search answers 200 or 429': (r) => r.status === 200 || r.status === 429 });
      return;
    }
    case 'page_home':
      res = http.get(`${base}/`, params(p.name, p.kind));
      break;
    case 'page_post':
      // The post's page by its blog's id and its own (frontend/pages/post.vue); the site answers 301 to the address
      // with the blog's nickname and the slug, which is followed.
      res = http.get(`${base}/u/${found.blog || 'blog'}/${post}`, params(p.name, p.kind, { redirects: 2 }));
      break;
    default:
      throw new Error(`unknown path ${p.name}`);
  }
  rateLimited.add(res.status === 429);
  check(res, { [`${p.name} answers 200`]: (r) => r.status === 200 });
}

function metric(data, name) {
  const m = data.metrics[name];
  return m ? m.values : null;
}

function line(label, values) {
  if (!values) return `  ${label.padEnd(26)} -`;
  const ms = (v) => `${v.toFixed(1)} ms`.padStart(10);
  return `  ${label.padEnd(26)} p50 ${ms(values.med)}  p95 ${ms(values['p(95)'])}  p99 ${ms(values['p(99)'])}  max ${ms(values.max)}`;
}

// A short text summary on the console and the full summary as JSON (scripts/load-test.ps1 copies it to artifacts/).
export function handleSummary(data) {
  const requests = metric(data, 'http_reqs');
  const failed = metric(data, 'http_req_failed');
  const dropped = metric(data, 'dropped_iterations');
  const limited = metric(data, 'search_limited');
  const rateLimitedValues = metric(data, 'rate_limited');
  const out = [
    `load test: profile ${profile}, ${base}${hostHeader ? ` (Host ${hostHeader})` : ''}`,
    `  requests                   ${requests ? `${requests.count} at ${requests.rate.toFixed(1)}/s` : '-'}`,
    `  failed                     ${failed ? `${(failed.rate * 100).toFixed(2)} %` : '-'}`,
    `  dropped iterations         ${dropped ? dropped.count : 0}`,
    `  answered 429 (not search)  ${rateLimitedValues ? `${(rateLimitedValues.rate * 100).toFixed(1)} %` : '-'}`,
    `  search answered 429        ${limited ? `${(limited.rate * 100).toFixed(1)} %` : '-'}`,
    line('feeds', metric(data, 'http_req_duration{kind:feed}')),
    line('other API reads', metric(data, 'http_req_duration{kind:api}')),
    line('pages', metric(data, 'http_req_duration{kind:page}')),
  ];
  for (const p of paths) {
    const values = data.metrics[`http_req_duration{name:${p.name}}`];
    if (values) out.push(line(`  ${p.name}`, values.values));
  }
  out.push('thresholds:');
  for (const [name, m] of Object.entries(data.metrics)) {
    for (const [rule, t] of Object.entries(m.thresholds || {})) if (rule !== 'max>=0') out.push(`  ${t.ok ? 'ok  ' : 'FAIL'} ${name} ${rule}`);
  }
  return { stdout: `${out.join('\n')}\n`, [summaryPath]: JSON.stringify(data, null, 2) };
}
