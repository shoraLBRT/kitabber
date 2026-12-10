<script setup lang="ts">
// A bar chart of one number by day (E16-20, ADR-0252): one bar a day, oldest on the left, scaled to the largest day.
// It is a picture for the eye — a screen reader hears its summary, and the table under it holds every number. The bars
// stretch with the width, so a year fits a phone without scrolling; each bar names its day and number on hover.
import { computed } from 'vue'
import { formatDate, formatNumber, t } from '../../i18n'

const props = defineProps<{
  /** The days, oldest first, `yyyy-MM-dd`, with their numbers. */
  points: { day: string; value: number }[]
  /** What the picture says to a screen reader. */
  label: string
}>()

const height = 100
const max = computed(() => Math.max(1, ...props.points.map((point) => point.value)))
const width = computed(() => Math.max(1, props.points.length))
const bars = computed(() =>
  props.points.map((point, index) => ({
    ...point,
    x: index + 0.1,
    h: point.value === 0 ? 0 : Math.max(1, (point.value / max.value) * height),
  })),
)
const shortDay = (day: string) =>
  formatDate(`${day}T12:00:00Z`, { day: 'numeric', month: 'short', timeZone: 'UTC' })
</script>

<template>
  <figure class="stats-chart" data-testid="stats-chart">
    <svg
      class="stats-chart__svg"
      :viewBox="`0 0 ${width} ${height}`"
      preserveAspectRatio="none"
      role="img"
      :aria-label="label"
    >
      <rect
        v-for="bar in bars"
        :key="bar.day"
        class="stats-chart__bar"
        :x="bar.x"
        :y="height - bar.h"
        width="0.8"
        :height="bar.h"
        :data-day="bar.day"
      >
        <title>{{ shortDay(bar.day) }}: {{ formatNumber(bar.value) }}</title>
      </rect>
    </svg>
    <figcaption v-if="points.length > 0" class="stats-chart__axis" aria-hidden="true">
      <span>{{ shortDay(points[0]!.day) }}</span>
      <span>{{ t('stats.chartMax', { count: formatNumber(max) }) }}</span>
      <span>{{ shortDay(points[points.length - 1]!.day) }}</span>
    </figcaption>
  </figure>
</template>

<style scoped>
.stats-chart {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  min-width: 0;
}

.stats-chart__svg {
  display: block;
  width: 100%;
  height: calc(var(--space-16) * 2);
  border-bottom: var(--size-border) solid var(--color-border-strong);
}

.stats-chart__bar {
  fill: var(--color-accent);
}

.stats-chart__axis {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-variant-numeric: tabular-nums;
}
</style>
