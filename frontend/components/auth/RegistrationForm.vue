<script setup lang="ts">
// Registration (E03-01, FR-AUTH): email and password, then the code from the letter with a resend timer. Shown on the
// /register page and, `embedded`, inside the sign-in window (AuthWindow, E03-04), which gives the heading instead.
// The calls come in as `api` (api/registration.ts), so the form is tested without a server. When the code is
// accepted the provider has signed the person in and the form emits `confirmed`; the page then finishes the sign-in.
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import { formatCountdown, passwordMinLength, type RegistrationApi } from '../../api/registration'
import { trackFunnelStep } from '../../composables/useFunnels'
import { t } from '../../i18n'
import I18nText from '../../i18n/I18nText'

const props = defineProps<{ api: RegistrationApi; embedded?: boolean }>()
const emit = defineEmits<{ confirmed: [] }>()

const unreachable = t('auth.unreachable')

const step = ref<'form' | 'code'>('form')
const email = ref('')
const password = ref('')
const code = ref('')
const registrationId = ref('')
const loading = ref(false)
const resending = ref(false)
const emailError = ref<string>()
const passwordError = ref<string>()
const codeError = ref<string>()
const formError = ref<string>()
const notice = ref<string>()
const resendLeft = ref(0)
let timer: ReturnType<typeof setInterval> | undefined

const canSubmit = computed(() => email.value.trim() !== '' && password.value !== '')
const canConfirm = computed(() => /^\d{6}$/.test(code.value.trim()))

function startTimer(seconds: number) {
  stopTimer()
  resendLeft.value = seconds
  timer = setInterval(() => {
    resendLeft.value = Math.max(0, resendLeft.value - 1)
    if (resendLeft.value === 0) stopTimer()
  }, 1000)
}

function stopTimer() {
  if (timer) clearInterval(timer)
  timer = undefined
}

// The sign-up funnel (E17-09, ADR-0268): the form shown, the code sent, the address confirmed — with consent only.
onMounted(() => trackFunnelStep('signup', 'opened'))
onBeforeUnmount(stopTimer)

function fieldErrors(body: unknown): Record<string, unknown> {
  const errors = (body as { errors?: Record<string, unknown> } | undefined)?.errors
  return errors ?? {}
}

function tooSoon(retryAfter: number | undefined) {
  return t('auth.tooOften', { time: formatCountdown(retryAfter ?? 60) })
}

async function register() {
  emailError.value = passwordError.value = formError.value = undefined
  if (password.value.length < passwordMinLength) {
    passwordError.value = t('auth.registrationPasswordTooShort', { min: passwordMinLength })
    return
  }
  loading.value = true
  const result = await props.api.register(email.value.trim(), password.value)
  loading.value = false
  if (result.status === 202) {
    const sent = result.body as { registrationId: string; resendAfterSeconds: number }
    registrationId.value = sent.registrationId
    step.value = 'code'
    trackFunnelStep('signup', 'code-sent')
    code.value = ''
    codeError.value = notice.value = undefined
    startTimer(sent.resendAfterSeconds)
    return
  }
  if (result.status === 400) {
    const errors = fieldErrors(result.body)
    if ('email' in errors) emailError.value = t('auth.badEmail')
    if ('password' in errors)
      passwordError.value = t('auth.registrationPasswordLength', { min: passwordMinLength })
    if (!emailError.value && !passwordError.value) formError.value = t('auth.checkEmailAndPassword')
    return
  }
  if (result.status === 409) {
    emailError.value = t('auth.emailTaken')
    return
  }
  formError.value = result.status === 429 ? tooSoon(result.retryAfter) : unreachable
}

async function resend() {
  codeError.value = notice.value = undefined
  resending.value = true
  const result = await props.api.resend(registrationId.value)
  resending.value = false
  if (result.status === 202) {
    startTimer((result.body as { resendAfterSeconds: number }).resendAfterSeconds)
    notice.value = t('auth.codeResent')
    return
  }
  if (result.status === 429) {
    startTimer(result.retryAfter ?? 60)
    return
  }
  if (result.status === 404) {
    backToForm(t('auth.registrationExpired'))
    return
  }
  codeError.value = unreachable
}

async function confirm() {
  codeError.value = notice.value = undefined
  loading.value = true
  const result = await props.api.confirm(registrationId.value, code.value.trim())
  loading.value = false
  if (result.status === 204) {
    stopTimer()
    trackFunnelStep('signup', 'confirmed')
    emit('confirmed')
    return
  }
  if (result.status === 400) {
    codeError.value = t('auth.badCode')
    return
  }
  if (result.status === 409) {
    backToForm(t('auth.emailConfirmedElsewhere'))
    return
  }
  codeError.value = result.status === 429 ? tooSoon(result.retryAfter) : unreachable
}

function backToForm(message?: string) {
  stopTimer()
  step.value = 'form'
  formError.value = message
}
</script>

<template>
  <section
    class="registration"
    :class="{ 'registration--embedded': embedded }"
    data-testid="registration"
    :aria-labelledby="embedded ? undefined : 'registration-title'"
  >
    <h1 v-if="!embedded" id="registration-title" class="registration__title">{{ t('auth.registration') }}</h1>

    <form v-if="step === 'form'" class="registration__form" novalidate @submit.prevent="register">
      <p class="registration__lead">{{ t('auth.registrationLead') }}</p>
      <UiField
        v-model="email"
        :label="t('auth.email')"
        type="email"
        name="email"
        autocomplete="email"
        inputmode="email"
        required
        :error="emailError"
      />
      <UiField
        v-model="password"
        :label="t('auth.password')"
        type="password"
        name="password"
        autocomplete="new-password"
        required
        :hint="t('auth.passwordHint', { min: passwordMinLength })"
        :error="passwordError"
      />
      <p v-if="formError" class="registration__error" role="alert">{{ formError }}</p>
      <UiButton type="submit" block :loading="loading" :disabled="!canSubmit">{{
        t('auth.register')
      }}</UiButton>
    </form>

    <form v-else class="registration__form" novalidate @submit.prevent="confirm">
      <I18nText tag="p" class="registration__lead" keypath="auth.codeSent" :params="{ minutes: 30 }">
        <template #email
          ><strong>{{ email.trim() }}</strong></template
        >
      </I18nText>
      <UiField
        v-model="code"
        :label="t('auth.code')"
        name="code"
        autocomplete="one-time-code"
        inputmode="numeric"
        maxlength="6"
        required
        :error="codeError"
      />
      <p v-if="notice" class="registration__notice" role="status">{{ notice }}</p>
      <UiButton type="submit" block :loading="loading" :disabled="!canConfirm">{{
        t('auth.confirm')
      }}</UiButton>
      <div class="registration__resend">
        <p v-if="resendLeft > 0" class="registration__timer" data-testid="resend-timer" aria-live="polite">
          {{ t('auth.resendIn', { time: formatCountdown(resendLeft) }) }}
        </p>
        <UiButton v-else variant="ghost" block :loading="resending" @click="resend">{{
          t('auth.resend')
        }}</UiButton>
        <UiButton variant="ghost" block @click="backToForm()">{{ t('auth.changeEmail') }}</UiButton>
      </div>
    </form>
  </section>
</template>

<style scoped>
.registration {
  max-width: var(--size-measure);
  margin: 0 auto;
  padding: var(--space-8) var(--space-4);
  box-sizing: border-box;
}

.registration--embedded {
  padding: 0;
}

.registration__title {
  margin: 0 0 var(--space-4);
  font-size: var(--font-size-2xl);
}

.registration__form {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.registration__lead,
.registration__timer {
  margin: 0;
  color: var(--color-muted);
}

.registration__timer {
  font-size: var(--font-size-sm);
  text-align: center;
}

.registration__error {
  margin: 0;
  color: var(--color-danger);
}

.registration__notice {
  margin: 0;
  color: var(--color-success);
}

.registration__resend {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}
</style>
