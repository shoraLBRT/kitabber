<script setup lang="ts">
// The statistics of a blog or a topic (E16-20, FR-STATS, ADR-0252) for its owner: the openings of its posts by day as a
// chart and a table, the subscribers (all of them now and the new ones of the period), and the posts opened most, for
// the period of StatsPeriodPicker.vue. Both tables download as CSV files made here from the numbers shown. The views
// come from the analytics database with a delay of up to an hour; when it does not answer, the page says so and still
// shows the subscribers. States: loading, error (with a retry), only the owner, not found, unavailable, nothing in the
// period.
import { computed, ref } from 'vue'
import StatsChart from './StatsChart.vue'
import StatsPeriodPicker from './StatsPeriodPicker.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { moscowToday, statsPath, type StatsPeriod } from '../../api/post-stats'
import {
  blogStatsDaysCsv,
  blogStatsFileName,
  blogStatsTopCsv,
  downloadCsv,
  type BlogStats,
  type BlogStatsApi,
} from '../../api/blog-stats'
import { formatDate, formatNumber, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    blogId: string
    api: BlogStatsApi
    /** Today by Moscow time, `yyyy-MM-dd`; the clock of the browser by default. */
    today?: string
    /** Saves a CSV file; the browser's download by default. */
    save?: (name: string, text: string) => void
  }>(),
  { today: undefined, save: undefined },
)

type State =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'forbidden' }
  | { status: 'not-found' }
  | { status: 'found'; stats: BlogStats }

const state = ref<State>({ status: 'loading' })
const today = computed(() => props.today ?? moscowToday())
let current: StatsPeriod = {}
let request = 0

async function load(period: StatsPeriod) {
  current = period
  const mine = ++request
  state.value = { status: 'loading' }
  const result = await props.api.get(props.blogId, period)
  if (mine !== request) return
  if (result.status === 200 && result.body) state.value = { status: 'found', stats: result.body as BlogStats }
  else if (result.status === 403) state.value = { status: 'forbidden' }
  else if (result.status === 404) state.value = { status: 'not-found' }
  else state.value = { status: 'error' }
}

const found = computed(() => (state.value.status === 'found' ? state.value.stats : null))
const title = computed(() => t(found.value?.kind === 'topic' ? 'blogStats.topicTitle' : 'blogStats.title'))
const empty = computed(() => found.value !== null && found.value.opens + found.value.impressions === 0)
const newestFirst = computed(() => [...(found.value?.days ?? [])].reverse())
const points = computed(() => (found.value?.days ?? []).map((day) => ({ day: day.day, value: day.opens })))
const chartLabel = computed(() =>
  t('blogStats.chartLabel', {
    count: formatNumber(found.value?.opens ?? 0),
    max: formatNumber(Math.max(0, ...points.value.map((point) => point.value))),
  }),
)
const shortDay = (day: string) =>
  formatDate(`${day}T12:00:00Z`, { day: 'numeric', month: 'short', timeZone: 'UTC' })
const longDay = (day: string) =>
  formatDate(`${day}T12:00:00Z`, { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' })
const published = (at: string | null | undefined) =>
  at ? formatDate(at, { day: 'numeric', month: 'short', year: 'numeric' }) : '—'

function store(name: string, text: string) {
  if (props.save) props.save(name, text)
  else downloadCsv(name, text)
}

function downloadDays() {
  if (!found.value) return
  store(
    blogStatsFileName('days', found.value),
    blogStatsDaysCsv(found.value, [
      t('stats.day'),
      t('stats.opens'),
      t('stats.impressions'),
      t('stats.readThroughs'),
      t('blogStats.newSubscribers'),
    ]),
  )
}

function downloadTop() {
  if (!found.value) return
  store(
    blogStatsFileName('top-posts', found.value),
    blogStatsTopCsv(found.value, [
      t('blogStats.place'),
      t('blogStats.post'),
      t('blogStats.published'),
      t('stats.opens'),
      t('stats.impressions'),
      t('stats.readThroughs'),
      t('blogStats.postId'),
    ]),
  )
}
</script>

<template>
  <section class="blog-stats" aria-labelledby="blog-stats-title" data-testid="blog-stats">
    <h1 id="blog-stats-title" class="blog-stats__title">{{ title }}</h1>

    <StatsPeriodPicker :today="today" @change="load" />

    <div
      v-if="state.status === 'loading'"
      class="blog-stats__loading"
      :aria-label="t('stats.loading')"
      role="status"
    >
      <UiSkeleton shape="block" height="5rem" />
      <UiSkeleton shape="block" height="8rem" />
    </div>
    <UiState v-else-if="state.status === 'error'" tone="error" data-testid="stats-error">
      {{ t('blogStats.failed') }}
      <template #actions>
        <UiButton @click="load(current)">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>
    <UiState v-else-if="state.status === 'forbidden'" tone="forbidden" data-testid="stats-forbidden">
      {{ t('blogStats.forbidden') }}
    </UiState>
    <UiState v-else-if="state.status === 'not-found'" tone="not-found" data-testid="stats-not-found">
      {{ t('blogStats.notFound') }}
    </UiState>
    <template v-else-if="found">
      <p class="blog-stats__muted" data-testid="stats-range">
        {{ longDay(found.from) }} — {{ longDay(found.to) }}
      </p>
      <p
        v-if="!found.available"
        class="blog-stats__note blog-stats__note--warning"
        role="status"
        data-testid="stats-unavailable"
      >
        {{ t('blogStats.unavailable') }}
      </p>
      <dl class="blog-stats__totals" data-testid="stats-totals">
        <div class="blog-stats__total">
          <dt>{{ t('stats.opens') }}</dt>
          <dd data-testid="stats-opens">{{ formatNumber(found.opens) }}</dd>
        </div>
        <div class="blog-stats__total">
          <dt>{{ t('stats.impressions') }}</dt>
          <dd data-testid="stats-impressions">{{ formatNumber(found.impressions) }}</dd>
        </div>
        <div class="blog-stats__total">
          <dt>{{ t('blogStats.subscribers') }}</dt>
          <dd data-testid="stats-subscribers">{{ formatNumber(found.subscribers) }}</dd>
        </div>
        <div class="blog-stats__total">
          <dt>{{ t('blogStats.newSubscribers') }}</dt>
          <dd data-testid="stats-new-subscribers">{{ formatNumber(found.newSubscribers) }}</dd>
        </div>
      </dl>
      <p class="blog-stats__muted">
        {{ t('blogStats.hint') }} {{ t('stats.delayHint') }} {{ t('blogStats.subscribersHint') }}
      </p>

      <p v-if="found.available && empty" class="blog-stats__empty" data-testid="stats-empty">
        {{ t('blogStats.empty') }}
      </p>
      <template v-else-if="found.available">
        <h2 class="blog-stats__heading">{{ t('blogStats.chart') }}</h2>
        <StatsChart :points="points" :label="chartLabel" />

        <h2 class="blog-stats__heading">{{ t('blogStats.top') }}</h2>
        <p class="blog-stats__muted">{{ t('blogStats.topHint') }}</p>
        <p v-if="found.topPosts.length === 0" class="blog-stats__muted" data-testid="stats-no-top">
          {{ t('blogStats.noTop') }}
        </p>
        <template v-else>
          <div class="blog-stats__scroll">
            <table class="blog-stats__table" data-testid="stats-top">
              <thead>
                <tr>
                  <th scope="col" class="blog-stats__number">{{ t('blogStats.place') }}</th>
                  <th scope="col">{{ t('blogStats.post') }}</th>
                  <th scope="col" class="blog-stats__number">{{ t('stats.opens') }}</th>
                  <th scope="col" class="blog-stats__number">{{ t('stats.impressions') }}</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="(post, index) in found.topPosts" :key="post.postId" :data-post="post.postId">
                  <td class="blog-stats__number">{{ index + 1 }}</td>
                  <th scope="row" class="blog-stats__post">
                    <NuxtLink v-if="found.kind === 'personal'" :to="statsPath(post.postId)" dir="auto">{{
                      post.title || t('blogStats.untitled')
                    }}</NuxtLink>
                    <span v-else class="blog-stats__name" dir="auto">{{
                      post.title || t('blogStats.untitled')
                    }}</span>
                    <span class="blog-stats__muted">{{ published(post.publishedAt) }}</span>
                  </th>
                  <td class="blog-stats__number">{{ formatNumber(post.opens) }}</td>
                  <td class="blog-stats__number">{{ formatNumber(post.impressions) }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <div>
            <UiButton variant="secondary" size="sm" data-testid="stats-download-top" @click="downloadTop">
              {{ t('blogStats.downloadTop') }}
            </UiButton>
          </div>
        </template>
      </template>

      <template v-if="!empty || !found.available">
        <h2 class="blog-stats__heading">{{ t('stats.days') }}</h2>
        <div class="blog-stats__scroll">
          <table class="blog-stats__table" data-testid="stats-days">
            <thead>
              <tr>
                <th scope="col">{{ t('stats.day') }}</th>
                <th scope="col" class="blog-stats__number">{{ t('stats.opens') }}</th>
                <th scope="col" class="blog-stats__number">{{ t('stats.impressions') }}</th>
                <th scope="col" class="blog-stats__number">{{ t('blogStats.newSubscribers') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="day in newestFirst" :key="day.day">
                <th scope="row">{{ shortDay(day.day) }}</th>
                <td class="blog-stats__number">{{ formatNumber(day.opens) }}</td>
                <td class="blog-stats__number">{{ formatNumber(day.impressions) }}</td>
                <td class="blog-stats__number">{{ formatNumber(day.newSubscribers) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>
      <div>
        <UiButton variant="secondary" size="sm" data-testid="stats-download-days" @click="downloadDays">
          {{ t('blogStats.downloadDays') }}
        </UiButton>
      </div>
    </template>
  </section>
</template>

<style scoped>
.blog-stats {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.blog-stats__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.blog-stats__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.blog-stats__loading {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.blog-stats__note {
  margin: 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  font-size: var(--font-size-sm);
}

.blog-stats__note--warning {
  border: var(--size-border) solid var(--color-warning);
}

.blog-stats__totals {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(calc(var(--space-16) * 2), 1fr));
  gap: var(--space-3);
  margin: 0;
}

.blog-stats__total {
  display: flex;
  flex-direction: column-reverse;
  gap: var(--space-1);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
}

.blog-stats__total dt {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.blog-stats__total dd {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
  overflow-wrap: anywhere;
  font-variant-numeric: tabular-nums;
}

.blog-stats__empty {
  margin: 0;
}

.blog-stats__heading {
  margin: var(--space-2) 0 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.blog-stats__scroll {
  max-width: 100%;
  overflow-x: auto;
}

.blog-stats__table {
  width: 100%;
  border-collapse: collapse;
  font-size: var(--font-size-sm);
}

.blog-stats__table th,
.blog-stats__table td {
  padding: var(--space-2);
  border-bottom: var(--size-border) solid var(--color-border);
  text-align: start;
  font-weight: var(--font-weight-medium);
}

.blog-stats__table thead th {
  color: var(--color-muted);
}

.blog-stats__table .blog-stats__number {
  text-align: end;
  font-variant-numeric: tabular-nums;
}

.blog-stats__post {
  overflow-wrap: anywhere;
}

.blog-stats__post a,
.blog-stats__name {
  display: block;
  color: var(--color-text);
}

.blog-stats__post a:hover {
  color: var(--color-accent);
}

/* The page has no side margins on a phone: what stands outside the cards keeps its own. */
@media (max-width: 639px) {
  .blog-stats {
    padding: 0 var(--space-4);
  }
}
</style>
