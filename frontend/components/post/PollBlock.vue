<script setup lang="ts">
// A poll of a post (E05-16, ADR-0146, docs/ui/post.md): the question and the options come with the post's document and
// are drawn on the server; the reader's vote and the counts come from the Polls API in the browser. A guest sees the
// options and «Войдите, чтобы проголосовать». A reader who has not voted picks one option (radio buttons), or several
// in a multiple-choice poll (checkboxes), and presses «Проголосовать»; only then do the counts appear: a bar and a
// percent per option, the reader's choice marked, the number of voters. «Изменить голос» brings the choice back with the
// vote picked (a new vote replaces the old one on the server), «Отменить голос» takes it back. The author sees the counts
// without voting. An anonymous poll says so; no one sees who voted for what.
// States on the figure: data-state `loading`, `vote` (the choice), `results`, `error` (with «Повторить»), and
// `preview` in the preview of a draft (E05-23, ADR-0149): the options are shown and cannot be picked, nothing is asked.
import { computed, inject, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { pollShares, type PollLookup, type PollView, type PollVoteResult } from '../../api/polls'
import { keepFocus } from '../../utils/focus'
import type { PollData } from '../../utils/polls'
import { postPreviewKey } from '../../utils/post-preview'
import { t } from '../../i18n'

const props = defineProps<{ poll: PollData }>()

const account = useAccount()
const requireAccount = useRequireAccount()
const toast = useToast()

const preview = inject(postPreviewKey, false)
const status = ref<'loading' | 'found' | 'error' | 'preview'>(preview ? 'preview' : 'loading')
const view = ref<PollView | null>(null)
const picked = ref<string[]>([])
const changing = ref(false)
const busy = ref(false)
// The results and the options take each other's place, and the pressed button goes with them.
const figure = ref<HTMLElement>()
const controls = 'button:not(:disabled), input:checked, input'

const id = computed(() => props.poll.poll)
const voted = computed(() => (view.value?.mine.length ?? 0) > 0)
const shares = computed(() => pollShares(view.value))
const showResults = computed(() => status.value === 'found' && view.value?.results != null && !changing.value)
const state = computed(() =>
  status.value === 'found' ? (showResults.value ? 'results' : 'vote') : status.value,
)
const voters = computed(() => view.value?.results?.voters ?? 0)

async function load() {
  status.value = 'loading'
  const found = await $fetch<PollLookup>('/bff/poll', { query: { id: id.value } }).catch((): PollLookup => ({
    status: 'error',
  }))
  if (found.status === 'found') {
    view.value = found.view
    picked.value = [...found.view.mine]
    status.value = 'found'
  } else {
    status.value = 'error'
  }
}

onMounted(() => {
  if (!preview) void load()
})

function toggle(option: string, on: boolean) {
  if (props.poll.multiple)
    picked.value = on ? [...picked.value, option] : picked.value.filter((o) => o !== option)
  else picked.value = on ? [option] : []
}

async function send(options: string[]) {
  if (busy.value) return
  busy.value = true
  const result = await $fetch<PollVoteResult>('/bff/poll-vote', {
    method: 'POST',
    body: { id: id.value, options },
  }).catch((): PollVoteResult => ({ status: 'error' }))
  busy.value = false
  if (result.status === 'done') {
    view.value = result.view
    picked.value = [...result.view.mine]
    changing.value = false
    void keepFocus(figure.value, controls)
    return
  }
  if (result.status === 'unauthorized') {
    requireAccount(`poll:${id.value}`, () => {})
    return
  }
  toast.show(result.status === 'refused' ? result.message : t('post.pollVoteFailed'), { tone: 'error' })
}

function vote() {
  requireAccount(`poll:${id.value}`, () => void send(picked.value))
}

function change() {
  picked.value = [...(view.value?.mine ?? [])]
  changing.value = true
  void keepFocus(figure.value, controls)
}

function cancel() {
  picked.value = [...(view.value?.mine ?? [])]
  changing.value = false
  void keepFocus(figure.value, controls)
}
</script>

<template>
  <figure
    ref="figure"
    class="poll-block"
    data-testid="post-block-poll"
    :data-state="state"
    :aria-busy="status === 'loading'"
  >
    <figcaption class="poll-block__question">{{ poll.question }}</figcaption>
    <p v-if="poll.anonymous || poll.multiple" class="poll-block__meta">
      <span v-if="poll.anonymous" data-testid="poll-anonymous">{{ t('post.pollAnonymous') }}</span>
      <span v-if="poll.multiple">{{ t('post.pollMultiple') }}</span>
    </p>

    <template v-if="showResults">
      <ul class="poll-block__results" data-testid="poll-results">
        <li
          v-for="option in poll.options"
          :key="option.id"
          class="poll-block__result"
          :class="{ 'poll-block__result--mine': view!.mine.includes(option.id) }"
          data-testid="poll-result"
          :aria-label="
            t('post.pollOptionResult', {
              text: option.text,
              percent: shares[option.id]?.percent ?? 0,
              votes: shares[option.id]?.votes ?? 0,
            })
          "
        >
          <span class="poll-block__bar" :style="{ inlineSize: `${shares[option.id]?.percent ?? 0}%` }" />
          <span class="poll-block__text">
            {{ option.text }}
            <span v-if="view!.mine.includes(option.id)" class="poll-block__mine"
              >· {{ t('post.pollMine') }}</span
            >
          </span>
          <span class="poll-block__percent" data-testid="poll-percent"
            >{{ shares[option.id]?.percent ?? 0 }}%</span
          >
        </li>
      </ul>
      <div class="poll-block__footer">
        <span data-testid="poll-voters">{{ t('post.pollVoters', { count: voters }) }}</span>
        <span class="poll-block__actions">
          <UiButton
            v-if="voted"
            variant="ghost"
            size="sm"
            data-testid="poll-change"
            :busy="busy"
            @click="change"
          >
            {{ t('post.pollChange') }}
          </UiButton>
          <UiButton
            v-if="voted"
            variant="ghost"
            size="sm"
            data-testid="poll-retract"
            :busy="busy"
            @click="send([])"
          >
            {{ t('post.pollRetract') }}
          </UiButton>
          <UiButton v-else variant="secondary" size="sm" data-testid="poll-start" @click="change">
            {{ t('post.pollVote') }}
          </UiButton>
        </span>
      </div>
    </template>

    <template v-else>
      <fieldset class="poll-block__options" :disabled="status !== 'found' || busy">
        <legend class="visually-hidden">{{ poll.question }}</legend>
        <label
          v-for="option in poll.options"
          :key="option.id"
          class="poll-block__option"
          data-testid="poll-option"
        >
          <input
            :type="poll.multiple ? 'checkbox' : 'radio'"
            :name="`poll-${poll.poll}`"
            :value="option.id"
            :checked="picked.includes(option.id)"
            @change="toggle(option.id, ($event.target as HTMLInputElement).checked)"
          />
          <span>{{ option.text }}</span>
        </label>
      </fieldset>
      <p v-if="status === 'loading'" class="visually-hidden" role="status">{{ t('post.pollLoading') }}</p>
      <div v-if="status === 'error'" class="poll-block__footer" role="alert">
        <span>{{ t('post.pollFailed') }}</span>
        <UiButton variant="secondary" size="sm" data-testid="poll-retry" @click="load">{{
          t('post.pollRetry')
        }}</UiButton>
      </div>
      <p v-else-if="status === 'preview'" class="poll-block__footer" data-testid="poll-preview">
        {{ t('post.pollPreview') }}
      </p>
      <div v-else class="poll-block__footer">
        <UiButton
          v-if="!account.signedIn"
          variant="secondary"
          size="sm"
          data-testid="poll-sign-in"
          @click="requireAccount(`poll:${poll.poll}`, () => {})"
        >
          {{ t('post.pollSignIn') }}
        </UiButton>
        <template v-else>
          <UiButton
            size="sm"
            data-testid="poll-vote"
            :disabled="picked.length === 0 || status !== 'found'"
            :loading="busy"
            @click="vote"
          >
            {{ t('post.pollVote') }}
          </UiButton>
          <UiButton v-if="changing" variant="ghost" size="sm" data-testid="poll-cancel" @click="cancel">
            {{ t('post.pollCancel') }}
          </UiButton>
        </template>
      </div>
    </template>
  </figure>
</template>

<style scoped>
.poll-block {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  margin: 0;
  min-width: 0;
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.poll-block__question {
  font-weight: var(--font-weight-medium);
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
  overflow-wrap: anywhere;
}

.poll-block__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  margin: 0;
  font-size: var(--font-size-sm);
  color: var(--color-muted);
}

.poll-block__options {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  border: 0;
  min-width: 0;
}

.poll-block__option {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  cursor: pointer;
  overflow-wrap: anywhere;
}

.poll-block__option input {
  flex: none;
  margin: 0;
}

.poll-block__results {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  list-style: none;
}

.poll-block__result {
  position: relative;
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  overflow: hidden;
}

.poll-block__result--mine {
  border-color: var(--color-accent);
}

.poll-block__bar {
  position: absolute;
  inset-block: 0;
  inset-inline-start: 0;
  background: color-mix(in srgb, var(--color-accent) 18%, transparent);
}

.poll-block__text,
.poll-block__percent {
  position: relative;
}

.poll-block__text {
  flex: 1;
  min-width: 0;
  overflow-wrap: anywhere;
}

.poll-block__mine {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.poll-block__percent {
  font-variant-numeric: tabular-nums;
  font-weight: var(--font-weight-medium);
}

.poll-block__footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
  font-size: var(--font-size-sm);
  color: var(--color-muted);
}

.poll-block__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1);
}
</style>
