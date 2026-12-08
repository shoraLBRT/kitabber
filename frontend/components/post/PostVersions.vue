<script setup lang="ts">
// «История версий» of the author's post (E07-09, FR-POST, docs/ui/post.md, ADR-0156): a dialog (a full-screen sheet on
// a phone) with the versions the post keeps, the newest first, and what the chosen one changed against the version
// before it — removed and added blocks, and the words of a changed block (utils/version-diff.ts). «Вернуть эту
// версию» asks first and brings it back as a new version (`restored` with the post as it now is); the polls stay as
// they are now, and the dialog warns when the version has no poll the post has now. States: loading, empty, error with
// «Повторить», for the list and for one version.
import { computed, ref, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { useToast } from '../../composables/useToast'
import {
  postVersionsApi,
  type PostVersion,
  type PostVersionList,
  type PostVersionSummary,
  type PostVersionsApi,
} from '../../api/post-versions'
import { personName } from '../../api/co-author'
import type { Post } from '../../api/posts'
import { diffBlocks, diffWords, hasChanges } from '../../utils/version-diff'
import { locale, t } from '../../i18n'

const props = defineProps<{
  postId: string
  /** The revision of the post the page shows: a rollback is made over it (ADR-0131). */
  revision: number
  /** The calls of the history; the site's server makes them (api/post-versions.ts). */
  api?: PostVersionsApi
}>()

const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ restored: [post: Post] }>()

const toast = useToast()
const calls = computed(() => props.api ?? postVersionsApi())

// A fixed time zone keeps the server and the browser on the same text.
const dateFormat = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
  timeZone: 'UTC',
})

type ListState =
  { status: 'loading' } | { status: 'error' } | { status: 'ready'; items: PostVersionSummary[]; cap: number }
type VersionState = { status: 'loading' } | { status: 'error' } | { status: 'ready' }

const list = ref<ListState>({ status: 'loading' })
const selected = ref<number | null>(null)
const versions = ref(new Map<number, PostVersion>())
const versionState = ref<VersionState>({ status: 'loading' })
const confirming = ref(false)
const restoring = ref(false)

async function loadList() {
  list.value = { status: 'loading' }
  const result = await calls.value.list(props.postId)
  if (result.status !== 200) {
    list.value = { status: 'error' }
    return
  }
  const body = result.body as PostVersionList
  list.value = { status: 'ready', items: body.items, cap: body.cap }
  if (body.items.length > 0) await select(body.items[0]!.number)
}

// The version before the chosen one in the history: what it is compared with; none for the oldest kept.
const previousNumber = computed(() => {
  if (list.value.status !== 'ready' || selected.value === null) return null
  const items = list.value.items
  const index = items.findIndex((item) => item.number === selected.value)
  return index >= 0 && index + 1 < items.length ? items[index + 1]!.number : null
})

async function fetchVersion(number: number): Promise<boolean> {
  if (versions.value.has(number)) return true
  const result = await calls.value.get(props.postId, number)
  if (result.status !== 200) return false
  versions.value.set(number, result.body as PostVersion)
  return true
}

async function select(number: number) {
  selected.value = number
  confirming.value = false
  versionState.value = { status: 'loading' }
  const previous = previousNumber.value
  const loaded = await Promise.all([fetchVersion(number), previous === null ? true : fetchVersion(previous)])
  if (selected.value !== number) return
  versionState.value = loaded.every(Boolean) ? { status: 'ready' } : { status: 'error' }
}

const chosen = computed(() => (selected.value === null ? null : (versions.value.get(selected.value) ?? null)))
const before = computed(() =>
  previousNumber.value === null ? null : (versions.value.get(previousNumber.value) ?? null),
)
const changes = computed(() =>
  chosen.value
    ? diffBlocks(before.value?.blocks ?? [], chosen.value.blocks).filter((change) => change.kind !== 'same')
    : [],
)
const titleParts = computed(() =>
  chosen.value && before.value && (before.value.title ?? '') !== (chosen.value.title ?? '')
    ? diffWords(before.value.title ?? '', chosen.value.title ?? '')
    : null,
)
const unchanged = computed(
  () => before.value !== null && titleParts.value === null && !hasChanges(changes.value),
)

function kindLabel(item: Pick<PostVersionSummary, 'kind' | 'restoredFrom'>): string {
  switch (item.kind) {
    case 'published':
      return t('versions.kindPublished')
    case 'republished':
      return t('versions.kindRepublished')
    case 'restored':
      return t('versions.kindRestored', { number: item.restoredFrom ?? '?' })
    default:
      return t('versions.kindEdited')
  }
}

async function restore() {
  const version = chosen.value
  if (!version) return
  restoring.value = true
  const result = await calls.value.restore(props.postId, version.number, props.revision)
  restoring.value = false
  if (result.status === 200) {
    toast.show(t('versions.restoreDone', { number: version.number }), { tone: 'success' })
    emit('restored', result.body as Post)
    versions.value = new Map()
    open.value = false
    return
  }
  toast.show(
    result.status === 409
      ? t('versions.restoreConflict')
      : result.status === 400
        ? t('versions.restoreInvalid')
        : t('versions.restoreFailed'),
    { tone: 'error' },
  )
}

watch(
  open,
  (value) => {
    if (!value) return
    versions.value = new Map()
    selected.value = null
    void loadList()
  },
  { immediate: true },
)
</script>

<template>
  <UiModal v-model:open="open" :title="t('versions.title')" fullscreen>
    <div class="versions" data-testid="post-versions">
      <div v-if="list.status === 'loading'" class="versions__loading" :aria-label="t('versions.loading')">
        <UiSkeleton v-for="n in 3" :key="n" class="versions__skeleton" />
      </div>
      <UiState v-else-if="list.status === 'error'" tone="error" data-testid="post-versions-error">
        {{ t('versions.failed') }}
        <template #actions>
          <UiButton variant="secondary" @click="loadList">{{ t('versions.retry') }}</UiButton>
        </template>
      </UiState>
      <UiState v-else-if="list.items.length === 0" data-testid="post-versions-empty">{{
        t('versions.empty')
      }}</UiState>
      <template v-else>
        <ol class="versions__list" :aria-label="t('versions.list')">
          <li v-for="item in list.items" :key="item.number">
            <button
              type="button"
              class="versions__item"
              :aria-pressed="item.number === selected"
              data-testid="post-version"
              @click="select(item.number)"
            >
              <span class="versions__item-title"
                >{{ t('versions.number', { number: item.number }) }}
                <span v-if="item.current" class="versions__current">{{ t('versions.current') }}</span></span
              >
              <span class="versions__muted"
                >{{ kindLabel(item) }} ·
                <time :datetime="item.createdAt">{{ dateFormat.format(new Date(item.createdAt)) }}</time> ·
                {{ t('versions.words', { count: item.words })
                }}<template v-if="item.byCoAuthor">
                  · {{ t('versions.byCoAuthor', { name: personName(item.coAuthor) }) }}</template
                ></span
              >
            </button>
          </li>
        </ol>
        <p class="versions__muted versions__cap">{{ t('versions.cap', { count: list.cap }) }}</p>

        <section class="versions__detail" aria-live="polite">
          <p v-if="versionState.status === 'loading'" class="versions__muted">
            {{ t('versions.versionLoading') }}
          </p>
          <UiState v-else-if="versionState.status === 'error'" tone="error">
            {{ t('versions.versionFailed') }}
            <template #actions>
              <UiButton variant="secondary" @click="selected !== null && select(selected)">{{
                t('versions.retry')
              }}</UiButton>
            </template>
          </UiState>
          <template v-else-if="chosen">
            <h3 class="versions__heading">{{ t('versions.changes') }}</h3>
            <p v-if="!before" class="versions__muted">{{ t('versions.firstVersion') }}</p>
            <p v-else-if="unchanged" class="versions__muted" data-testid="post-version-unchanged">
              {{ t('versions.noChanges') }}
            </p>
            <div v-if="titleParts" class="versions__change" data-testid="post-version-title">
              <span class="versions__label">{{ t('versions.titleChanged') }}</span>
              <p class="versions__text">
                <template v-for="(part, i) in titleParts" :key="i">
                  <ins v-if="part.kind === 'added'" class="versions__ins">{{ part.text }}</ins>
                  <del v-else-if="part.kind === 'removed'" class="versions__del">{{ part.text }}</del>
                  <span v-else>{{ part.text }}</span>
                </template>
              </p>
            </div>
            <div
              v-for="(change, i) in changes"
              :key="i"
              :class="['versions__change', `versions__change--${change.kind}`]"
              :data-kind="change.kind"
              data-testid="post-version-change"
            >
              <span v-if="change.kind === 'added'" class="versions__label">{{ t('versions.added') }}</span>
              <span v-else-if="change.kind === 'removed'" class="versions__label">{{
                t('versions.removed')
              }}</span>
              <p v-if="change.kind === 'changed'" class="versions__text">
                <template v-for="(part, j) in change.parts" :key="j">
                  <ins v-if="part.kind === 'added'" class="versions__ins">{{ part.text }}</ins>
                  <del v-else-if="part.kind === 'removed'" class="versions__del">{{ part.text }}</del>
                  <span v-else>{{ part.text }}</span>
                </template>
              </p>
              <p v-else-if="change.text" class="versions__text">
                <ins v-if="change.kind === 'added'" class="versions__ins">{{ change.text }}</ins>
                <del v-else class="versions__del">{{ change.text }}</del>
              </p>
              <p v-else class="versions__text versions__muted">{{ t('versions.noText') }}</p>
            </div>

            <div v-if="!chosen.current" class="versions__restore">
              <UiButton
                v-if="!confirming"
                variant="secondary"
                data-testid="post-version-restore"
                @click="confirming = true"
                >{{ t('versions.restore') }}</UiButton
              >
              <div v-else class="versions__confirm" role="group" :aria-label="t('versions.restore')">
                <p class="versions__heading">{{ t('versions.restoreConfirm', { number: chosen.number }) }}</p>
                <p class="versions__text">{{ t('versions.restoreConfirmText') }}</p>
                <p
                  v-if="chosen.dropsPolls"
                  class="versions__text versions__warning"
                  data-testid="post-version-polls"
                >
                  {{ t('versions.restoreDropsPolls') }}
                </p>
                <div class="versions__actions">
                  <UiButton variant="secondary" @click="confirming = false">{{
                    t('actions.cancel')
                  }}</UiButton>
                  <UiButton
                    :loading="restoring"
                    data-testid="post-version-restore-confirm"
                    @click="restore"
                    >{{ t('versions.restore') }}</UiButton
                  >
                </div>
              </div>
            </div>
          </template>
        </section>
      </template>
    </div>
  </UiModal>
</template>

<style scoped>
.versions {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.versions__loading {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.versions__skeleton {
  height: var(--space-8);
}

.versions__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  max-height: calc(var(--size-menu) * 1.2);
  margin: 0;
  padding: 0;
  overflow-y: auto;
  list-style: none;
}

.versions__item {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--space-1);
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid transparent;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.versions__item:hover {
  background: var(--color-surface-subtle);
}

.versions__item[aria-pressed='true'] {
  border-color: var(--color-border-strong);
  background: var(--color-surface-subtle);
}

.versions__item-title {
  font-weight: var(--font-weight-bold);
}

.versions__current {
  margin-left: var(--space-2);
  color: var(--color-accent);
  font-weight: var(--font-weight-regular);
}

.versions__muted {
  color: var(--color-muted);
}

.versions__cap {
  margin: 0;
  font-size: var(--font-size-sm);
}

.versions__detail {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.versions__heading {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.versions__change {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-2) var(--space-3);
  border-left: calc(var(--size-border) * 3) solid var(--color-border);
}

.versions__change--added {
  border-left-color: var(--color-success);
}

.versions__change--removed {
  border-left-color: var(--color-danger);
}

.versions__label {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.versions__text {
  margin: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

.versions__ins {
  background: color-mix(in srgb, var(--color-success) 18%, transparent);
  color: var(--color-text);
  text-decoration: none;
}

.versions__del {
  background: color-mix(in srgb, var(--color-danger) 14%, transparent);
  color: var(--color-text);
  text-decoration: line-through;
}

.versions__warning {
  color: var(--color-danger);
}

.versions__restore,
.versions__confirm {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--space-2);
}

.versions__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}
</style>
