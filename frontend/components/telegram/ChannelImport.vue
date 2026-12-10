<script setup lang="ts">
// The import of one linked channel's history (E19-20, FR-TG-2, ADR-0241), the last steps of the wizard: «Что
// переносим» lets the author choose the period (the whole history or from a date), whether the files are copied and
// whether reposts of other channels come too (#660, ADR-0247), and says what always stays (the post with the link code,
// empty messages, posts already there); the date is the author's local midnight. «Перенос» shows the progress while the import runs in the background, «Итог» the counts
// and the skipped and failed posts with links to the originals. The API has no event for the progress, so the screen asks
// for it every `pollMs` while the import runs. A stopped import says why in plain words and, unless the channel was
// unlinked, offers to go on from where it stopped; «unavailable» is what the real gateway answers until history can be
// read (ADR-0241, #647). The comments of the channel's discussion group come too unless the author unticks them (#677,
// ADR-0255); the report says in plain words when they could not be read. Going on keeps the choices the import was started with; «Перенести заново» repeats them.
// The fallback (E19-08, ADR-0253): the history can come from a Telegram Desktop export the author uploads — a ZIP with
// result.json — which needs no access of the platform to Telegram; a stopped import offers it, and the API's refusals
// (another channel, not an export, too large) are told in plain words.
import { computed, onBeforeUnmount, onMounted, ref, useId } from 'vue'
import {
  channelArchiveMaxBytes,
  problemCode,
  type ChannelImport,
  type ChannelImportChoices,
  type ChannelImportProblem,
  type ChannelsOutcome,
  type TelegramChannelsApi,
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
const period = ref<'all' | 'since'>('all')
const sinceDate = ref('')
const copyMedia = ref(true)
const includeReposts = ref(false)
const importComments = ref(true)
const dateError = ref<string | null>(null)
const source = ref<'telegram' | 'archive'>('telegram')
const archive = ref<File | null>(null)
const archiveError = ref<string | null>(null)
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
  // No import yet: the site's server answers 204, the API itself 404.
  if (result.status === 200 && result.body) present(result.body as ChannelImport)
  else if ([200, 204, 404].includes(result.status)) show('choose')
  else show('error')
}

function chosen(): ChannelImportChoices | null {
  dateError.value = null
  if (period.value === 'since' && !sinceDate.value) {
    dateError.value = t('telegram.import.period.dateMissing')
    return null
  }
  return {
    since: period.value === 'since' ? new Date(`${sinceDate.value}T00:00:00`).toISOString() : null,
    copyMedia: copyMedia.value,
    includeReposts: includeReposts.value,
    importComments: importComments.value,
  }
}

function begin() {
  const choices = chosen()
  if (!choices) return
  if (source.value === 'archive') void upload(choices)
  else void start(choices)
}

function pick(event: Event) {
  archive.value = (event.target as HTMLInputElement).files?.[0] ?? null
  archiveError.value = null
}

function archiveProblem(file: File | null): string | null {
  if (!file) return t('telegram.import.archive.missing')
  if (!file.name.toLowerCase().endsWith('.zip')) return t('telegram.import.archive.notZip')
  if (file.size > channelArchiveMaxBytes) return t('telegram.import.archive.tooLarge')
  return null
}

const archiveRefusals: Record<string, string> = {
  archive_invalid: t('telegram.import.archive.invalid'),
  archive_not_channel: t('telegram.import.archive.notChannel'),
  archive_too_large: t('telegram.import.archive.tooLarge'),
  import_running: t('telegram.import.archive.running'),
  channel_not_linked: t('telegram.import.notLinked'),
}

async function upload(choices: ChannelImportChoices) {
  archiveError.value = archiveProblem(archive.value)
  if (archiveError.value || !archive.value) return
  starting.value = true
  failure.value = null
  const result = await props.api.startArchiveImport(props.channel, archive.value, choices)
  starting.value = false
  if (!alive || !take(result)) return
  if (result.status === 202 || result.status === 200) {
    present(result.body as ChannelImport)
    return
  }
  const code = problemCode(result.body)
  archiveError.value =
    code === 'archive_wrong_channel'
      ? t('telegram.import.archive.wrongChannel', { name: props.name })
      : ((code && archiveRefusals[code]) ??
        (result.status === 413 ? t('telegram.import.archive.tooLarge') : null))
  if (!archiveError.value) failure.value = t('telegram.import.startFailed')
}

// The history from a file instead: the choices screen with the export chosen.
function fromFile() {
  source.value = 'archive'
  failure.value = null
  show('choose')
}

function again() {
  const last = report.value
  if (last?.source === 'archive') {
    fromFile()
    return
  }
  void start(
    last
      ? {
          since: last.since,
          copyMedia: last.copyMedia,
          includeReposts: last.includeReposts,
          importComments: last.importComments,
        }
      : undefined,
  )
}

async function start(choices?: ChannelImportChoices) {
  starting.value = true
  failure.value = null
  const result = choices
    ? await props.api.startImport(props.channel, choices)
    : await props.api.startImport(props.channel)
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
const commentsFailures: Record<string, string> = {
  no_access: t('telegram.import.commentsFailure.noAccess'),
  unavailable: t('telegram.import.commentsFailure.unavailable'),
}
const commentsFailureText = computed(() => {
  const code = report.value?.commentsFailure
  return code ? (commentsFailures[code] ?? t('telegram.import.commentsFailure.unknown')) : null
})
const canGoOn = computed(() => stopped.value && report.value?.stopReason !== 'unlinked')

const today = new Date(Date.now() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 10)

const reasons: Record<string, string> = {
  repost: t('telegram.import.reason.repost'),
  link_code: t('telegram.import.reason.linkCode'),
  empty: t('telegram.import.reason.empty'),
  already_there: t('telegram.import.reason.alreadyThere'),
  invalid: t('telegram.import.reason.invalid'),
  rejected: t('telegram.import.reason.rejected'),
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
      <fieldset class="import__group" data-testid="channel-import-source">
        <legend class="import__subtitle">{{ t('telegram.import.sourceTitle') }}</legend>
        <label class="import__option">
          <input
            v-model="source"
            type="radio"
            value="telegram"
            class="import__control"
            data-testid="channel-import-from-telegram"
          />
          <span>{{ t('telegram.import.source.telegram') }}</span>
        </label>
        <label class="import__option">
          <input
            v-model="source"
            type="radio"
            value="archive"
            class="import__control"
            data-testid="channel-import-from-archive"
          />
          <span>{{ t('telegram.import.source.archive') }}</span>
        </label>
        <div v-if="source === 'archive'" class="import__date">
          <label :for="`${id}-archive`" class="import__label">{{ t('telegram.import.archive.label') }}</label>
          <input
            :id="`${id}-archive`"
            type="file"
            accept=".zip,application/zip"
            class="import__input import__file"
            :aria-invalid="archiveError ? 'true' : undefined"
            :aria-describedby="archiveError ? `${id}-archive-hint ${id}-archive-error` : `${id}-archive-hint`"
            data-testid="channel-import-archive"
            @change="pick"
          />
          <p :id="`${id}-archive-hint`" class="import__text">{{ t('telegram.import.archive.hint') }}</p>
          <p
            v-if="archiveError"
            :id="`${id}-archive-error`"
            class="import__failure"
            role="alert"
            data-testid="channel-import-archive-error"
          >
            {{ archiveError }}
          </p>
        </div>
      </fieldset>
      <fieldset class="import__group" data-testid="channel-import-period">
        <legend class="import__subtitle">{{ t('telegram.import.periodTitle') }}</legend>
        <label class="import__option">
          <input
            v-model="period"
            type="radio"
            value="all"
            class="import__control"
            data-testid="channel-import-all"
          />
          <span>{{ t('telegram.import.period.all') }}</span>
        </label>
        <label class="import__option">
          <input
            v-model="period"
            type="radio"
            value="since"
            class="import__control"
            data-testid="channel-import-from-date"
          />
          <span>{{ t('telegram.import.period.since') }}</span>
        </label>
        <div v-if="period === 'since'" class="import__date">
          <label :for="`${id}-since`" class="import__label">{{ t('telegram.import.period.date') }}</label>
          <input
            :id="`${id}-since`"
            v-model="sinceDate"
            type="date"
            class="import__input"
            :max="today"
            :aria-invalid="dateError ? 'true' : undefined"
            :aria-describedby="dateError ? `${id}-since-hint ${id}-since-error` : `${id}-since-hint`"
            data-testid="channel-import-since"
          />
          <p :id="`${id}-since-hint`" class="import__text">{{ t('telegram.import.period.dateHint') }}</p>
          <p
            v-if="dateError"
            :id="`${id}-since-error`"
            class="import__failure"
            role="alert"
            data-testid="channel-import-since-error"
          >
            {{ dateError }}
          </p>
        </div>
      </fieldset>
      <fieldset class="import__group">
        <legend class="import__subtitle">{{ t('telegram.import.extrasTitle') }}</legend>
        <label class="import__option">
          <input
            v-model="copyMedia"
            type="checkbox"
            class="import__control"
            :aria-describedby="`${id}-media-hint`"
            data-testid="channel-import-media"
          />
          <span>{{ t('telegram.import.media') }}</span>
        </label>
        <p :id="`${id}-media-hint`" class="import__text import__hint">{{ t('telegram.import.mediaHint') }}</p>
        <label class="import__option">
          <input
            v-model="includeReposts"
            type="checkbox"
            class="import__control"
            :aria-describedby="`${id}-reposts-hint`"
            data-testid="channel-import-reposts"
          />
          <span>{{ t('telegram.import.reposts') }}</span>
        </label>
        <p :id="`${id}-reposts-hint`" class="import__text import__hint">
          {{ t('telegram.import.repostsHint') }}
        </p>
        <label class="import__option">
          <input
            v-model="importComments"
            type="checkbox"
            class="import__control"
            :aria-describedby="`${id}-comments-hint`"
            data-testid="channel-import-comments"
          />
          <span>{{ t('telegram.import.comments') }}</span>
        </label>
        <p :id="`${id}-comments-hint`" class="import__text import__hint">
          {{ t('telegram.import.commentsHint') }}
        </p>
      </fieldset>
      <h3 class="import__subtitle">{{ t('telegram.import.carriedTitle') }}</h3>
      <ul class="import__list">
        <li>{{ t('telegram.import.carried.posts') }}</li>
        <li>{{ t('telegram.import.carried.quiet') }}</li>
      </ul>
      <h3 class="import__subtitle">{{ t('telegram.import.leftTitle') }}</h3>
      <ul class="import__list">
        <li>{{ t('telegram.import.left.code') }}</li>
        <li>{{ t('telegram.import.left.empty') }}</li>
        <li>{{ t('telegram.import.left.twice') }}</li>
      </ul>
      <p v-if="failure" class="import__failure" role="alert" data-testid="channel-import-failure">
        {{ failure }}
      </p>
      <div class="import__actions">
        <UiButton :loading="starting" data-testid="channel-import-start" @click="begin()">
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

      <p v-if="commentsFailureText" class="import__failure" data-testid="channel-import-comments-failure">
        {{ commentsFailureText }}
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
          v-if="stopped && report.stopReason === 'unavailable'"
          variant="secondary"
          data-testid="channel-import-from-file"
          @click="fromFile()"
        >
          {{ t('telegram.import.archive.fromFile') }}
        </UiButton>
        <UiButton
          v-else-if="!stopped"
          variant="secondary"
          :loading="starting"
          data-testid="channel-import-again"
          @click="again()"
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

.import__group {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
  margin: 0;
  padding: 0;
  border: 0;
}

.import__group > legend {
  margin-bottom: var(--space-2);
  padding: 0;
}

.import__option {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: var(--size-touch);
  cursor: pointer;
}

.import__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.import__hint {
  margin-top: calc(-1 * var(--space-2));
  padding-left: calc(var(--size-icon-sm) + var(--space-3));
}

.import__date {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding-left: calc(var(--size-icon-sm) + var(--space-3));
}

.import__label {
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.import__file {
  width: 100%;
  max-width: 100%;
}

.import__input {
  align-self: flex-start;
  box-sizing: border-box;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font-family: inherit;
  font-size: var(--font-size-md);
}

.import__input:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.import__input[aria-invalid='true'] {
  border-color: var(--color-danger);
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
