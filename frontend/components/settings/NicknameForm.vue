<script setup lang="ts">
// The nickname of the person's own blog in the «Блог» section of the settings (E04-05, FR-PROFILE, ADR-0090). The
// shape is checked here as the person types; whether it is taken or reserved is asked of the API once the typing
// pauses (#415) and again by the save, which also counts the 30 days. The answers land under the field. While the 30 days run, the field is locked and says from when it opens again.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import { useToast } from '../../composables/useToast'
import { nicknameInputError, type NicknameCheck, type NicknameSave, type Profile } from '../../api/profiles'
import { locale, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    profile: Profile
    save: (nickname: string) => Promise<NicknameSave>
    /** Whether the nickname may be taken, by the rules of the save. */
    check: (nickname: string) => Promise<NicknameCheck>
    /** The pause in typing, in milliseconds, after which the nickname is checked. */
    delay?: number
    /** The current moment; the tests pass a fixed one. */
    now?: () => Date
  }>(),
  { delay: 400, now: undefined },
)
const emit = defineEmits<{ saved: [profile: Profile]; unauthorized: [] }>()

const toast = useToast()
const nickname = ref(props.profile.nickname ?? '')
const saving = ref(false)
const touched = ref(false)
const serverError = ref<string>()
const lockedMessage = ref<string>()
const availability = ref<'idle' | 'checking' | 'free' | 'failed'>('idle')

const changeableFrom = computed(() => {
  const from = props.profile.nicknameChangeableFrom
  return from && new Date(from) > (props.now?.() ?? new Date()) ? new Date(from) : null
})
const locked = computed(() => changeableFrom.value !== null || lockedMessage.value !== undefined)
const lockText = computed(
  () =>
    lockedMessage.value ??
    (changeableFrom.value
      ? t('settings.nicknameLockedUntil', {
          date: changeableFrom.value.toLocaleDateString(locale, {
            day: 'numeric',
            month: 'long',
            year: 'numeric',
          }),
        })
      : ''),
)
const normalized = computed(() => nickname.value.trim().replace(/^@/, '').toLowerCase())
const unchanged = computed(() => normalized.value === (props.profile.nickname ?? ''))
const error = computed(() =>
  touched.value ? (serverError.value ?? nicknameInputError(nickname.value) ?? undefined) : undefined,
)

// Every change starts a new check, so an answer about a nickname typed earlier is dropped.
let checks = 0
let timer: ReturnType<typeof setTimeout> | undefined

function cancelCheck() {
  checks++
  clearTimeout(timer)
  availability.value = 'idle'
}

async function ask(wanted: string) {
  const current = checks
  const result = await props.check(wanted)
  if (current !== checks) return
  if (result.status === 'refused') {
    availability.value = 'idle'
    serverError.value = result.message || t('settings.nicknameCheckFailed')
  } else {
    availability.value = result.status === 'free' ? 'free' : 'failed'
  }
}

watch(nickname, () => {
  serverError.value = undefined
  touched.value = true
  cancelCheck()
  if (saving.value || locked.value || unchanged.value || nicknameInputError(nickname.value)) return
  availability.value = 'checking'
  timer = setTimeout(() => void ask(normalized.value), props.delay)
})
onBeforeUnmount(cancelCheck)

async function submit() {
  touched.value = true
  if (saving.value || locked.value || unchanged.value || nicknameInputError(nickname.value)) return
  // The save checks the nickname itself: a check still running must not overwrite its answer.
  cancelCheck()
  saving.value = true
  try {
    const result = await props.save(normalized.value)
    if (result.status === 'saved') {
      nickname.value = result.profile.nickname ?? ''
      touched.value = false
      toast.show(t('settings.nicknameSaved'), { tone: 'success' })
      emit('saved', result.profile)
    } else if (result.status === 'invalid') {
      serverError.value = result.errors.nickname ?? t('settings.saveFailed')
    } else if (result.status === 'too-soon') {
      lockedMessage.value = result.message
    } else if (result.status === 'unauthorized') {
      emit('unauthorized')
    } else {
      toast.show(t('settings.saveFailed'), { tone: 'error' })
    }
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <form class="nickname-form" novalidate data-testid="nickname-form" @submit.prevent="submit">
    <UiField
      v-model="nickname"
      :label="t('settings.nickname')"
      :hint="t('settings.nicknameHint', { address: `/u/${normalized || '…'}` })"
      :error="error"
      :disabled="locked"
      autocomplete="off"
      data-field="nickname"
    />
    <p
      class="nickname-form__check"
      :class="{ 'nickname-form__check--free': availability === 'free' }"
      role="status"
      data-testid="nickname-check"
    >
      <template v-if="availability === 'checking'">{{ t('settings.nicknameChecking') }}</template>
      <template v-else-if="availability === 'free'"
        ><span aria-hidden="true">✓</span> {{ t('settings.nicknameFree') }}</template
      >
      <template v-else-if="availability === 'failed'">{{ t('settings.nicknameCheckFailed') }}</template>
    </p>
    <p v-if="locked" class="nickname-form__lock" role="status" data-testid="nickname-locked">
      {{ lockText }}
    </p>
    <div class="nickname-form__submit">
      <UiButton type="submit" :loading="saving" :disabled="locked || unchanged">{{
        t('settings.nicknameSave')
      }}</UiButton>
    </div>
  </form>
</template>

<style scoped>
.nickname-form {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.nickname-form__lock,
.nickname-form__check {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* The live region stays in the page while it is empty, without taking a gap of the form. */
.nickname-form__check:empty {
  position: absolute;
}

.nickname-form__check--free {
  color: var(--color-success);
}

.nickname-form__submit {
  display: flex;
  justify-content: flex-end;
}

@media (max-width: 639px) {
  .nickname-form__submit > :deep(.ui-button) {
    width: 100%;
  }
}
</style>
