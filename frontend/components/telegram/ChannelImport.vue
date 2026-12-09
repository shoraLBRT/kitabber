<script setup lang="ts">
// The import of one linked channel's history (E19-20, FR-TG-2, ADR-0241), the last steps of the wizard: «Что
// переносим» says what moves and what stays (the import itself has no options: reposts, the post with the link code and
// empty messages always stay), «Перенос» shows the progress while the import runs in the background, «Итог» the counts
// and the skipped and failed posts with links to the originals. The API has no event for the progress, so the screen asks
// for it every `pollMs` while the import runs. A stopped import says why in plain words and, unless the channel was
// unlinked, offers to go on from where it stopped; «unavailable» is what the real gateway answers until history can be
// read (ADR-0241, #647).
import { computed, onBeforeUnmount, onMounted, ref, useId } from 'vue'
import type {
  ChannelImport,
  ChannelImportProblem,
  ChannelsOutcome,
  TelegramChannelsApi,
} from '../../api/telegram-channels'
import UiButton from '../ui/UiButton.vue'
import { formatNumber, t } from '../../i18n'

export type ImportPhase = 'loading' | 'error' | 'choose' | 'progress' | 'result'

const props = withDefaults(
  defineProps<{ api: TelegramChannelsApi; channel: string; name: string; pollMs?: number }>(),
  { pollMs: 2000 },
)
const emit = defineEmits<{ back: []; unauthorized: []; phase: [phase: ImportPhase] }>()

const phase = ref<ImportPhase>('loading')
const report = ref<ChannelImport | null>(null)
const failure = ref<string | null>(null)
const starting = ref(false)
const id = useId()
let timer: ReturnType<typeof setTimeout> | undefined
let alive = true

function show(next: ImportPhase) {
  phase.value = next
  emit('phase', next)
}

function take(result: ChannelsOutcome): boolean {
  if (result.status === 401) {
    emit('unauthorized')
    return false
  }
  return true
}

function present(view: ChannelImport) {
  report.value = view
  show(view.status === 'running' ? 'progress' : 'result')
  if (view.status === 'running') schedule()
}

function schedule() {
  clearTimeout(timer)
  if (alive) timer = setTimeout(poll, props.pollMs)
}

async function poll() {
  const result = await props.api.loadImport(props.channel)
  if (!alive || !take(result)) return
  if (result.status === 200 && result.body) present(result.body as ChannelImport)
  // A failed look leaves the last progress on the screen and asks again.
  else schedule()
}

async function load() {
  show('loading')
  const result = await props.api.loadImport(props.channel)
  if (!alive || !take(result)) return
  // No import yet: the site's server answers null, the API itself 404.
  if (result.status === 200 && result.body) present(result.body as ChannelImport)
  else if (result.status === 200 || result.status === 404) show('choose')
  else show('error')
}

async function start() {
  starting.value = true
  failure.value = null
  const result = await props.api.startImport(props.channel)
  starting.value = false
  if (!alive || !take(result)) return
  if (result.status === 202 || result.status === 200) present(result.body as ChannelImport)
  else
    failure.value = result.status === 404 ? t('telegram.import.notLinked') : t('telegram.import.startFailed')
}

onMounted(load)
onBeforeUnmount(() => {
  alive = false
  clearTimeout(timer)
})

const stopped = computed(() => report.value?.status === 'stopped')
const stopText = computed(() => {
  switch (report.value?.stopReason) {
    case 'unavailable':
      return t('telegram.import.stop.unavailable')
    case 'no_access':
      return t('telegram.import.stop.noAccess')
    case 'unlinked':
      return t('telegram.import.stop.unlinked')
    default:
      return t('telegram.import.stop.unknown')
  }
})
const canGoOn = computed(() => stopped.value && report.value?.stopReason !== 'unlinked')

const reasons: Record<string, string> = {
  repost: t('telegram.import.reason.repost'),
  link_code: t('telegram.import.reason.linkCode'),
  empty: t('telegram.import.reason.empty'),
  already_there: t('telegram.import.reason.alreadyThere'),
  invalid: t('telegram.import.reason.invalid'),
}
const reasonOf = (problem: ChannelImportProblem) =>
  reasons[problem.reason] ?? t('telegram.import.reason.invalid')
</script>

<template>
  <section class="import" :aria-labelledby="`${id}-title`" data-testid="channel-import">
    <div
      v-if="phase === 'loading'"
      class="import__body"
      aria-busy="true"
      data-testid="channel-import-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <h2 :id="`${id}-title`" class="visually-hidden">{{ t('telegram.import.title') }}</h2>
      <div class="import__skeleton" />
      <div class="import__skeleton import__skeleton--short" />
    </div>

    <div v-else-if="phase === 'error'" class="import__body" data-testid="channel-import-error">
      <h2 :id="`${id}-title`" class="import__title">{{ t('telegram.import.title') }}</h2>
      <p class="import__text" role="alert">{{ t('telegram.loadFailed') }}</p>
      <div class="import__actions">
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
        <UiButton variant="ghost" @click="emit('back')">{{ t('telegram.toChannels') }}</UiButton>
      </div>
    </div>

    <div v-else-if="phase === 'choose'" class="import__body" data-testid="channel-import-choose">
      <h2 :id="`${id}-title`" class="import__title">{{ t('telegram.import.chooseTitle', { name }) }}</h2>
      <p class="import__text">{{ t('telegram.import.chooseLead') }}</p>
      <h3 class="import__subtitle">{{ t('telegram.import.carriedTitle') }}</h3>
      <ul class="import__list">
        <li>{{ t('telegram.import.carried.posts') }}</li>
        <li>{{ t('telegram.import.carried.media') }}</li>
        <li>{{ t('telegram.import.carried.quiet') }}</li>
      </ul>
      <h3 class="import__subtitle">{{ t('telegram.import.leftTitle') }}</h3>
      <ul class="import__list">
        <li>{{ t('telegram.import.left.reposts') }}</li>
        <li>{{ t('telegram.import.left.code') }}</li>
        <li>{{ t('telegram.import.left.empty') }}</li>
        <li>{{ t('telegram.import.left.twice') }}</li>
      </ul>
      <p v-if="failure" class="import__failure" role="alert" data-testid="channel-import-failure">
        {{ failure }}
      </p>
      <div class="import__actions">
        <UiButton :loading="starting" data-testid="channel-import-start" @click="start()">
          {{ t('telegram.import.start') }}
        </UiButton>
        <UiButton variant="ghost" @click="emit('back')">{{ t('telegram.import.later') }}</UiButton>
      </div>
    </div>

    <div v-else-if="report" class="import__body" :data-testid="`channel-import-${phase}`">
      <h2 :id="`${id}-title`" class="import__title">
        {{
          phase === 'progress'
            ? t('telegram.import.running', { name })
            : stopped
              ? t('telegram.import.stopped')
              : t('telegram.import.finished')
        }}
      </h2>

      <template v-if="phase === 'progress'">
        <div
          class="import__bar"
          role="progressbar"
          :aria-label="t('telegram.import.progress')"
          aria-valuemin="0"
          aria-valuemax="100"
          :aria-valuenow="report.progress ?? undefined"
          :aria-valuetext="
            report.progress === null ? t('telegram.import.progressUnknown') : `${report.progress}%`
          "
          data-testid="channel-import-bar"
        >
          <div
            :class="['import__fill', { 'import__fill--unknown': report.progress === null }]"
            :style="report.progress === null ? undefined : { width: `${report.progress}%` }"
          />
        </div>
        <p class="import__text">{{ t('telegram.import.background') }}</p>
      </template>

      <p v-if="stopped" class="import__failure" role="alert" data-testid="channel-import-stop">
        {{ stopText }}
      </p>

      <dl class="import__counts" aria-live="polite" data-testid="channel-import-counts">
        <div class="import__count">
          <dt>{{ t('telegram.import.imported') }}</dt>
          <dd data-testid="channel-import-imported">{{ formatNumber(report.imported) }}</dd>
        </div>
        <div class="import__count">
          <dt>{{ t('telegram.import.skipped') }}</dt>
          <dd data-testid="channel-import-skipped">{{ formatNumber(report.skipped) }}</dd>
        </div>
        <div class="import__count">
          <dt>{{ t('telegram.import.failed') }}</dt>
          <dd data-testid="channel-import-failed">{{ formatNumber(report.failed) }}</dd>
        </div>
      </dl>

      <template v-if="phase === 'result' && report.problems.length">
        <h3 class="import__subtitle">{{ t('telegram.import.problems') }}</h3>
        <ul class="import__problems" data-testid="channel-import-problems">
          <li v-for="problem in report.problems" :key="problem.message" class="import__problem">
            <span :class="['import__outcome', `import__outcome--${problem.outcome}`]">
              {{
                problem.outcome === 'failed'
                  ? t('telegram.import.outcomeFailed')
                  : t('telegram.import.outcomeSkipped')
              }}
            </span>
            <span class="import__reason">{{ reasonOf(problem) }}</span>
            <a
              v-if="problem.url"
              :href="problem.url"
              class="import__link"
              target="_blank"
              rel="noopener noreferrer"
            >
              {{ t('telegram.import.original') }}
            </a>
          </li>
        </ul>
      </template>

      <p v-if="failure" class="import__failure" role="alert" data-testid="channel-import-failure">
        {{ failure }}
      </p>
      <div v-if="phase === 'result'" class="import__actions">
        <UiButton v-if="canGoOn" :loading="starting" data-testid="channel-import-resume" @click="start()">
          {{ t('telegram.import.resume') }}
        </UiButton>
        <UiButton
          v-else-if="!stopped"
          variant="secondary"
          :loading="starting"
          data-testid="channel-import-again"
          @click="start()"
        >
          {{ t('telegram.import.again') }}
        </UiButton>
        <UiButton variant="ghost" @click="emit('back')">{{ t('telegram.toChannels') }}</UiButton>
      </div>
      <div v-else class="import__actions">
        <UiButton variant="ghost" @click="emit('back')">{{ t('telegram.toChannels') }}</UiButton>
      </div>
    </div>
  </section>
</template>

<style scoped>
.import__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.import__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
  overflow-wrap: anywhere;
}

.import__subtitle {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-medium);
}

.import__text {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.import__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding-left: var(--space-5);
}

.import__failure {
  margin: 0;
  color: var(--color-danger);
}

.import__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
}

.import__bar {
  overflow: hidden;
  height: var(--space-2);
  border-radius: var(--radius-full);
  background: var(--color-surface-subtle);
}

.import__fill {
  height: 100%;
  border-radius: var(--radius-full);
  background: var(--color-accent);
  transition: width 0.2s ease;
}

.import__fill--unknown {
  width: 30%;
  animation: import-unknown 1.2s ease-in-out infinite alternate;
}

@keyframes import-unknown {
  from {
    margin-left: 0;
  }

  to {
    margin-left: 70%;
  }
}

@media (prefers-reduced-motion: reduce) {
  .import__fill,
  .import__fill--unknown {
    transition: none;
    animation: none;
  }
}

.import__counts {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: var(--space-3);
  margin: 0;
}

.import__count {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.import__count dt {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.import__count dd {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.import__problems {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.import__problem {
  display: flex;
  flex-wrap: wrap;
  align-items: baseline;
  gap: var(--space-2);
  font-size: var(--font-size-sm);
}

.import__outcome {
  font-weight: var(--font-weight-medium);
}

.import__outcome--failed {
  color: var(--color-danger);
}

.import__reason {
  color: var(--color-muted);
}

.import__link {
  color: var(--color-accent);
}

.import__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.import__skeleton--short {
  width: 60%;
}
</style>
