<script setup lang="ts">
// The period of the statistics (ADR-0251), shared by a post's (PostStats.vue) and a blog's (BlogStats.vue) pages: the
// last 7, 30 (the default) or 90 days, or one the person chooses, at most 366 days by Moscow time. It says which period
// to read once when it appears and again on every choice.
import { computed, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { maxStatsDays, presetPeriod, statsPresets, type StatsPeriod } from '../../api/post-stats'
import { t } from '../../i18n'

const props = defineProps<{
  /** Today by Moscow time, `yyyy-MM-dd`. */
  today: string
}>()

const emit = defineEmits<{ change: [period: StatsPeriod] }>()

const preset = ref<string>('30')
const customFrom = ref(presetPeriod(30, props.today).from)
const customTo = ref(props.today)
const invalid = ref(false)

function period(): StatsPeriod {
  return preset.value === 'custom'
    ? { from: customFrom.value, to: customTo.value }
    : presetPeriod(Number(preset.value), props.today)
}

function choose(id: string) {
  preset.value = id
  invalid.value = false
  if (id !== 'custom') emit('change', period())
}

function days(from: string, to: string): number {
  return (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000 + 1
}

function applyCustom() {
  const length = days(customFrom.value, customTo.value)
  invalid.value = !customFrom.value || !customTo.value || !(length >= 1 && length <= maxStatsDays)
  if (!invalid.value) emit('change', period())
}

onMounted(() => emit('change', period()))

const presets = computed(() => [
  ...statsPresets.map((count) => ({ id: String(count), label: t('stats.presetDays', { count }) })),
  { id: 'custom', label: t('stats.custom') },
])
</script>

<template>
  <fieldset class="stats-period">
    <legend class="stats-period__legend">{{ t('stats.period') }}</legend>
    <div class="stats-period__presets">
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
      class="stats-period__custom"
      data-testid="stats-custom"
      @submit.prevent="applyCustom"
    >
      <label class="stats-period__date">
        <span>{{ t('stats.from') }}</span>
        <input v-model="customFrom" type="date" :max="today" required data-testid="stats-from" />
      </label>
      <label class="stats-period__date">
        <span>{{ t('stats.to') }}</span>
        <input v-model="customTo" type="date" :max="today" required data-testid="stats-to" />
      </label>
      <UiButton type="submit" size="sm" data-testid="stats-apply">{{ t('stats.apply') }}</UiButton>
      <p v-if="invalid" class="stats-period__invalid" role="alert" data-testid="stats-invalid">
        {{ t('stats.invalidPeriod', { days: maxStatsDays }) }}
      </p>
    </form>
  </fieldset>
</template>

<style scoped>
.stats-period {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  border: 0;
  min-width: 0;
}

.stats-period__legend {
  margin-bottom: var(--space-2);
  padding: 0;
  font-weight: var(--font-weight-medium);
}

.stats-period__presets,
.stats-period__custom {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-end;
  gap: var(--space-2);
}

.stats-period__date {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  font-size: var(--font-size-sm);
}

.stats-period__date input {
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.stats-period__invalid {
  flex-basis: 100%;
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
