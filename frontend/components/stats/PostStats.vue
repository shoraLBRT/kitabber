<script setup lang="ts">
// The statistics of a post (E16-19, FR-STATS, ADR-0251) for its author: impressions in feeds, openings and
// read-throughs for a period, by day, and where the readers of the openings came from. The period is the last 7, 30
// (the default) or 90 days, or one the author chooses, at most 366 days. A post carried over from Telegram says so,
// and the openings by links from Telegram are a source of their own. The numbers come from the analytics database
// with a delay of up to an hour; when it does not answer, the page says so instead of showing zeros. States: loading,
// error (with a retry), only the author, not found, unavailable, nothing in the period.
import { computed, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  maxStatsDays,
  moscowToday,
  presetPeriod,
  statsPresets,
  type PostStats,
  type PostStatsApi,
  type StatsPeriod,
  type StatsSource,
} from '../../api/post-stats'
import { formatDate, formatNumber, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    postId: string
    api: PostStatsApi
    /** Today by Moscow time, `yyyy-MM-dd`; the clock of the browser by default. */
    today?: string
  }>(),
  { today: undefined },
)

type State =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'forbidden' }
  | { status: 'not-found' }
  | { status: 'found'; stats: PostStats }

const state = ref<State>({ status: 'loading' })
const preset = ref<string>('30')
const today = computed(() => props.today ?? moscowToday())
const customFrom = ref(presetPeriod(30, today.value).from)
const customTo = ref(today.value)
const invalid = ref(false)
let request = 0

async function load(period: StatsPeriod) {
  const current = ++request
  state.value = { status: 'loading' }
  const result = await props.api.get(props.postId, period)
  if (current !== request) return
  if (result.status === 200 && result.body) state.value = { status: 'found', stats: result.body as PostStats }
  else if (result.status === 403) state.value = { status: 'forbidden' }
  else if (result.status === 404) state.value = { status: 'not-found' }
  else state.value = { status: 'error' }
}

function period(): StatsPeriod {
  return preset.value === 'custom'
    ? { from: customFrom.value, to: customTo.value }
    : presetPeriod(Number(preset.value), today.value)
}

function choose(id: string) {
  preset.value = id
  invalid.value = false
  if (id !== 'custom') void load(period())
}

function days(from: string, to: string): number {
  return (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000 + 1
}

function applyCustom() {
  const length = days(customFrom.value, customTo.value)
  invalid.value = !customFrom.value || !customTo.value || !(length >= 1 && length <= maxStatsDays)
  if (!invalid.value) void load(period())
}

onMounted(() => load(period()))

const presets = computed(() => [
  ...statsPresets.map((count) => ({ id: String(count), label: t('stats.presetDays', { count }) })),
  { id: 'custom', label: t('stats.custom') },
])

const found = computed(() => (state.value.status === 'found' ? state.value.stats : null))
const empty = computed(
  () => found.value !== null && found.value.impressions + found.value.opens + found.value.readThroughs === 0,
)
const newestFirst = computed(() => [...(found.value?.days ?? [])].reverse())
const sourceName = (source: string) => t(`stats.sourceNames.${source as StatsSource}`)
const shortDay = (day: string) =>
  formatDate(`${day}T12:00:00Z`, { day: 'numeric', month: 'short', timeZone: 'UTC' })
const longDay = (day: string) =>
  formatDate(`${day}T12:00:00Z`, { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' })
</script>

<template>
  <section class="post-stats" aria-labelledby="post-stats-title" data-testid="post-stats">
    <h1 id="post-stats-title" class="post-stats__title">{{ t('stats.title') }}</h1>
    <p v-if="found?.title" class="post-stats__post" dir="auto">{{ found.title }}</p>

    <fieldset class="post-stats__period">
      <legend class="post-stats__legend">{{ t('stats.period') }}</legend>
      <div class="post-stats__presets">
        <UiButton
          v-for="item in presets"
          :key="item.id"
          size="sm"
          :variant="preset === item.id ? 'primary' : 'secondary'"
          :aria-pressed="preset === item.id"
          :data-testid="`stats-preset-${item.id}`"
          @click="choose(item.id)"
        >
          {{ item.label }}
        </UiButton>
      </div>
      <form
        v-if="preset === 'custom'"
        class="post-stats__custom"
        data-testid="stats-custom"
        @submit.prevent="applyCustom"
      >
        <label class="post-stats__date">
          <span>{{ t('stats.from') }}</span>
          <input v-model="customFrom" type="date" :max="today" required data-testid="stats-from" />
        </label>
        <label class="post-stats__date">
          <span>{{ t('stats.to') }}</span>
          <input v-model="customTo" type="date" :max="today" required data-testid="stats-to" />
        </label>
        <UiButton type="submit" size="sm" data-testid="stats-apply">{{ t('stats.apply') }}</UiButton>
        <p v-if="invalid" class="post-stats__invalid" role="alert" data-testid="stats-invalid">
          {{ t('stats.invalidPeriod', { days: maxStatsDays }) }}
        </p>
      </form>
    </fieldset>

    <div
      v-if="state.status === 'loading'"
      class="post-stats__loading"
      :aria-label="t('stats.loading')"
      role="status"
    >
      <UiSkeleton shape="block" height="5rem" />
      <UiSkeleton shape="block" height="5rem" />
    </div>
    <UiState v-else-if="state.status === 'error'" tone="error" data-testid="stats-error">
      {{ t('stats.failed') }}
      <template #actions>
        <UiButton @click="load(period())">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>
    <UiState v-else-if="state.status === 'forbidden'" tone="forbidden" data-testid="stats-forbidden">
      {{ t('stats.forbidden') }}
    </UiState>
    <UiState v-else-if="state.status === 'not-found'" tone="not-found" data-testid="stats-not-found">
      {{ t('stats.notFound') }}
    </UiState>
    <template v-else-if="found">
      <p class="post-stats__range" data-testid="stats-range">
        {{ longDay(found.from) }} — {{ longDay(found.to) }}
      </p>
      <p v-if="found.origin === 'telegram'" class="post-stats__note" data-testid="stats-telegram">
        {{ t('stats.telegram') }}
      </p>
      <p
        v-if="!found.available"
        class="post-stats__note post-stats__note--warning"
        role="status"
        data-testid="stats-unavailable"
      >
        {{ t('stats.unavailable') }}
      </p>
      <dl class="post-stats__totals" data-testid="stats-totals">
        <div class="post-stats__total">
          <dt>{{ t('stats.impressions') }}</dt>
          <dd data-testid="stats-impressions">{{ formatNumber(found.impressions) }}</dd>
        </div>
        <div class="post-stats__total">
          <dt>{{ t('stats.opens') }}</dt>
          <dd data-testid="stats-opens">{{ formatNumber(found.opens) }}</dd>
        </div>
        <div class="post-stats__total">
          <dt>{{ t('stats.readThroughs') }}</dt>
          <dd data-testid="stats-read-throughs">{{ formatNumber(found.readThroughs) }}</dd>
        </div>
      </dl>
      <p class="post-stats__hint">
        {{ t('stats.viewCount', { count: formatNumber(found.viewCount) }) }} {{ t('stats.delayHint') }}
        {{ t('stats.readThroughsHint') }}
      </p>

      <p v-if="found.available && empty" class="post-stats__empty" data-testid="stats-empty">
        {{ t('stats.empty') }}
      </p>
      <template v-else-if="found.available">
        <h2 class="post-stats__heading">{{ t('stats.sources') }}</h2>
        <p v-if="found.sources.length === 0" class="post-stats__hint">{{ t('stats.noSources') }}</p>
        <table v-else class="post-stats__table" data-testid="stats-sources">
          <thead>
            <tr>
              <th scope="col">{{ t('stats.source') }}</th>
              <th scope="col" class="post-stats__number">{{ t('stats.opens') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="item in found.sources" :key="item.source" :data-source="item.source">
              <th scope="row">{{ sourceName(item.source) }}</th>
              <td class="post-stats__number">{{ formatNumber(item.opens) }}</td>
            </tr>
          </tbody>
        </table>

        <h2 class="post-stats__heading">{{ t('stats.days') }}</h2>
        <div class="post-stats__scroll">
          <table class="post-stats__table" data-testid="stats-days">
            <thead>
              <tr>
                <th scope="col">{{ t('stats.day') }}</th>
                <th scope="col" class="post-stats__number">{{ t('stats.impressions') }}</th>
                <th scope="col" class="post-stats__number">{{ t('stats.opens') }}</th>
                <th scope="col" class="post-stats__number">{{ t('stats.readThroughs') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="day in newestFirst" :key="day.day">
                <th scope="row">{{ shortDay(day.day) }}</th>
                <td class="post-stats__number">{{ formatNumber(day.impressions) }}</td>
                <td class="post-stats__number">{{ formatNumber(day.opens) }}</td>
                <td class="post-stats__number">{{ formatNumber(day.readThroughs) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>
    </template>
  </section>
</template>

<style scoped>
.post-stats {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.post-stats__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.post-stats__post,
.post-stats__range,
.post-stats__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.post-stats__period {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  border: 0;
  min-width: 0;
}

.post-stats__legend {
  margin-bottom: var(--space-2);
  padding: 0;
  font-weight: var(--font-weight-medium);
}

.post-stats__presets,
.post-stats__custom {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-end;
  gap: var(--space-2);
}

.post-stats__date {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  font-size: var(--font-size-sm);
}

.post-stats__date input {
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.post-stats__invalid {
  flex-basis: 100%;
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.post-stats__loading {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.post-stats__note {
  margin: 0;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  font-size: var(--font-size-sm);
}

.post-stats__note--warning {
  border: var(--size-border) solid var(--color-warning);
}

.post-stats__totals {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: var(--space-3);
  margin: 0;
}

.post-stats__total {
  display: flex;
  flex-direction: column-reverse;
  gap: var(--space-1);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
}

.post-stats__total dt {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post-stats__total dd {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
  font-variant-numeric: tabular-nums;
}

.post-stats__empty {
  margin: 0;
}

.post-stats__heading {
  margin: var(--space-2) 0 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.post-stats__scroll {
  max-width: 100%;
  overflow-x: auto;
}

.post-stats__table {
  width: 100%;
  border-collapse: collapse;
  font-size: var(--font-size-sm);
}

.post-stats__table th,
.post-stats__table td {
  padding: var(--space-2);
  border-bottom: var(--size-border) solid var(--color-border);
  text-align: start;
  font-weight: var(--font-weight-medium);
}

.post-stats__table thead th {
  color: var(--color-muted);
}

.post-stats__table .post-stats__number {
  text-align: end;
  font-variant-numeric: tabular-nums;
}
</style>
