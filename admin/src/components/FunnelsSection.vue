<script setup lang="ts">
// The funnels of «Метрики» (E17-09, ADR-0268): the sign-up and publishing funnels over the period the metrics show. For
// every step — the attempts that passed every step before it, their share of the first step, and how many reached the
// step at all. The steps come only from visitors who allowed analytics, so these are shares, not the whole audience.
import { ref, watch } from 'vue'
import type { ApiClient } from '../api/client'
import { funnelName, isEmpty, loadFunnels, shareText, stepName, type Funnels } from '../api/funnels'

const props = defineProps<{ api: ApiClient; from: string; to: string }>()

const funnels = ref<Funnels | undefined>()
const problem = ref('')
const busy = ref(false)

async function load() {
  busy.value = true
  problem.value = ''
  const result = await loadFunnels(props.api, props.from, props.to)
  busy.value = false
  if (!result.ok) {
    funnels.value = undefined
    problem.value = result.message ?? 'Воронки не загрузились.'
    return
  }
  funnels.value = result.value
}

watch(() => [props.from, props.to], load, { immediate: true })
</script>

<template>
  <section class="funnels" aria-labelledby="funnels-title" data-testid="funnels">
    <h2 id="funnels-title" class="funnels__title">Воронки</h2>
    <p class="funnels__muted funnels__note">
      Шаги присылают только посетители, разрешившие аналитику; данные хранятся в нашей аналитической базе.
    </p>
    <p v-if="busy" class="funnels__muted" data-testid="funnels-loading">Загружаем воронки…</p>
    <template v-else-if="problem">
      <p class="funnels__problem" data-testid="funnels-error">{{ problem }}</p>
      <button type="button" class="funnels__button" @click="load">Повторить</button>
    </template>
    <template v-else-if="funnels">
      <p v-if="!funnels.available" class="funnels__problem" data-testid="funnels-unavailable">
        Аналитическая база сейчас недоступна — числа появятся, когда она ответит.
      </p>
      <p v-else-if="isEmpty(funnels)" class="funnels__muted" data-testid="funnels-empty">
        За период шагов воронок нет.
      </p>
      <div v-for="funnel in funnels.funnels" :key="funnel.funnel" class="funnels__scroll">
        <table class="funnels__table" :data-testid="`funnel-${funnel.funnel}`">
          <caption class="funnels__caption">
            {{
              funnelName(funnel.funnel)
            }}
          </caption>
          <thead>
            <tr>
              <th scope="col">Шаг</th>
              <th scope="col">Попытки</th>
              <th scope="col">От первого шага</th>
              <th scope="col">Дошли всего</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="step in funnel.steps" :key="step.step">
              <th scope="row">{{ stepName(step.step) }}</th>
              <td>{{ step.attempts }}</td>
              <td>{{ shareText(step.attempts, funnel.steps[0]?.attempts ?? 0) }}</td>
              <td>{{ step.reached }}</td>
            </tr>
          </tbody>
        </table>
      </div>
    </template>
  </section>
</template>

<style scoped>
.funnels {
  margin-top: var(--space-5);
}

.funnels__title {
  margin: 0 0 var(--space-2);
  font-size: var(--font-size-lg);
}

.funnels__muted {
  color: var(--color-muted);
}

.funnels__note {
  margin: 0 0 var(--space-3);
  font-size: var(--font-size-sm);
}

.funnels__problem {
  margin: 0 0 var(--space-3);
  color: var(--color-danger);
}

.funnels__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.funnels__scroll {
  max-width: 100%;
  margin-bottom: var(--space-4);
  overflow-x: auto;
}

.funnels__table {
  width: 100%;
  border-collapse: collapse;
  font-variant-numeric: tabular-nums;
}

.funnels__caption {
  padding: var(--space-2) 0;
  font-weight: var(--font-weight-medium, 500);
  text-align: left;
}

.funnels__table th,
.funnels__table td {
  padding: var(--space-2);
  border-bottom: var(--size-border) solid var(--color-border);
  text-align: right;
}

.funnels__table th:first-child {
  text-align: left;
}

.funnels__table thead th {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  font-weight: normal;
}
</style>
