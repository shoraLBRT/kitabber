<script setup lang="ts">
// «Метрики» (#188, ADR-0199): the platform's summary for an admin over a period of UTC days — the last 7, 30, 90 or 365
// days at once, or any dates up to a year. The tiles give the totals: registrations, posts, what went to the review
// queue and was decided there, and the moderation's reaction time (the average and the median from queueing to the
// decision); the table gives every day. Complaints are not here yet: they come with the queue of complaints (#161).
// Below, the sign-up and publishing funnels of the same period (E17-09, ADR-0268, FunnelsSection).
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import FunnelsSection from './FunnelsSection.vue'
import {
  durationText,
  lastDays,
  periodProblem,
  platformMetrics,
  presets,
  refusalText,
  type PlatformMetrics,
} from '../api/metrics'

const props = defineProps<{ api: ApiClient }>()

const initial = lastDays(30, new Date())
const from = ref(initial.from)
const to = ref(initial.to)
const preset = ref<number | undefined>(30)
const metrics = ref<PlatformMetrics | undefined>()
const problem = ref('')
const busy = ref(false)

const day = (value: string) =>
  new Date(`${value}T00:00:00Z`).toLocaleDateString('ru-RU', { dateStyle: 'medium', timeZone: 'UTC' })

async function load() {
  const wrong = periodProblem(from.value, to.value)
  if (wrong) {
    problem.value = wrong
    return
  }
  busy.value = true
  const result = await platformMetrics(props.api, from.value, to.value)
  busy.value = false
  if (!result.ok) {
    problem.value = refusalText(result.code, result.message)
    return
  }
  problem.value = ''
  metrics.value = result.value
}

function choose(days: number) {
  const period = lastDays(days, new Date())
  from.value = period.from
  to.value = period.to
  preset.value = days
  return load()
}

function typed() {
  preset.value = undefined
}

onMounted(load)
</script>

<template>
  <div class="metrics">
    <div class="metrics__presets" role="group" aria-label="Период">
      <button
        v-for="days in presets"
        :key="days"
        type="button"
        class="metrics__button"
        :aria-pressed="preset === days ? 'true' : 'false'"
        :disabled="busy"
        @click="choose(days)"
      >
        {{ days }} дней
      </button>
    </div>
    <form class="metrics__period" aria-label="Свой период" novalidate @submit.prevent="load">
      <label class="metrics__field">
        <span class="metrics__label">С</span>
        <input v-model="from" class="metrics__input" type="date" @input="typed" />
      </label>
      <label class="metrics__field">
        <span class="metrics__label">По</span>
        <input v-model="to" class="metrics__input" type="date" @input="typed" />
      </label>
      <button type="submit" class="metrics__button" :disabled="busy">Показать</button>
    </form>
    <p v-if="problem" class="metrics__problem" role="alert">{{ problem }}</p>

    <p v-if="metrics === undefined && !problem" class="metrics__muted">Загружаем…</p>
    <template v-if="metrics">
      <p class="metrics__muted" data-testid="metrics-period">
        {{ day(metrics.from) }} — {{ day(metrics.to) }}, дни по UTC
      </p>
      <dl class="metrics__tiles">
        <div class="metrics__tile">
          <dt class="metrics__label">Регистрации</dt>
          <dd class="metrics__value" data-testid="metric-registrations">{{ metrics.registrations }}</dd>
        </div>
        <div class="metrics__tile">
          <dt class="metrics__label">Посты</dt>
          <dd class="metrics__value" data-testid="metric-posts">{{ metrics.posts }}</dd>
        </div>
        <div class="metrics__tile">
          <dt class="metrics__label">На проверку</dt>
          <dd class="metrics__value" data-testid="metric-queued">{{ metrics.queued }}</dd>
        </div>
        <div class="metrics__tile">
          <dt class="metrics__label">Решено</dt>
          <dd class="metrics__value" data-testid="metric-decided">{{ metrics.decided }}</dd>
        </div>
        <div class="metrics__tile">
          <dt class="metrics__label">Время реакции</dt>
          <dd class="metrics__value" data-testid="metric-reaction">
            {{ durationText(metrics.averageDecisionSeconds) }}
          </dd>
          <dd class="metrics__muted metrics__note" data-testid="metric-median">
            медиана {{ durationText(metrics.medianDecisionSeconds) }}
          </dd>
        </div>
      </dl>
      <p class="metrics__muted metrics__note">
        Время реакции — от попадания в очередь проверки до решения модератора. Жалобы появятся здесь вместе с
        очередью жалоб.
      </p>

      <h2 class="metrics__subtitle">По дням</h2>
      <div class="metrics__scroll">
        <table class="metrics__table" data-testid="metrics-days">
          <thead>
            <tr>
              <th scope="col">День</th>
              <th scope="col">Регистрации</th>
              <th scope="col">Посты</th>
              <th scope="col">На проверку</th>
              <th scope="col">Решено</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in [...metrics.days].reverse()" :key="d.date">
              <th scope="row">{{ day(d.date) }}</th>
              <td>{{ d.registrations }}</td>
              <td>{{ d.posts }}</td>
              <td>{{ d.queued }}</td>
              <td>{{ d.decided }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <FunnelsSection :api="api" :from="metrics.from" :to="metrics.to" />
    </template>
  </div>
</template>

<style scoped>
.metrics {
  max-width: var(--size-measure);
}

.metrics__presets,
.metrics__period {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-3);
  align-items: flex-end;
  margin-bottom: var(--space-3);
}

.metrics__field {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.metrics__label {
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.metrics__input {
  box-sizing: border-box;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.metrics__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.metrics__button[aria-pressed='true'] {
  border-color: var(--color-text);
  font-weight: var(--font-weight-medium, 500);
}

.metrics__button:disabled {
  cursor: progress;
  opacity: 0.7;
}

.metrics__problem {
  margin: 0 0 var(--space-3);
  color: var(--color-danger);
}

.metrics__muted {
  color: var(--color-muted);
}

.metrics__note {
  margin: 0;
  font-size: var(--font-size-sm);
}

.metrics__tiles {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
  margin: var(--space-3) 0;
}

.metrics__tile {
  flex: 1 1 calc(var(--size-touch) * 3);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
}

.metrics__tile .metrics__label {
  display: block;
}

.metrics__value {
  margin: 0;
  font-size: var(--font-size-lg);
  font-variant-numeric: tabular-nums;
  font-weight: var(--font-weight-medium, 500);
}

.metrics__subtitle {
  margin: var(--space-5) 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.metrics__scroll {
  max-width: 100%;
  overflow-x: auto;
}

.metrics__table {
  width: 100%;
  border-collapse: collapse;
  font-variant-numeric: tabular-nums;
}

.metrics__table th,
.metrics__table td {
  padding: var(--space-2);
  border-bottom: var(--size-border) solid var(--color-border);
  text-align: right;
  white-space: nowrap;
}

.metrics__table th:first-child {
  text-align: left;
}

.metrics__table thead th {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-weight: normal;
}
</style>
