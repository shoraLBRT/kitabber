<script setup lang="ts">
// The «Аккаунт и вход» settings (FR-AUTH, docs/ui/settings.md) at /settings/account: the email change with a code
// from the new address (E03-06, ADR-0020), the password change (E03-05, ADR-0036), the sign-in providers with their
// linking and unlinking (E03-08, ADR-0115), the devices with «Выйти со всех устройств» (E03-09, ADR-0078), the newest
// sign-ins (E17-06b, ADR-0266) and the account's freezing and deletion (E03-11, ADR-0180). The calls go through the
// site's server (server/routes/bff/email*.ts, password.put.ts, identities*.ts, sessions*.ts, sign-ins.get.ts,
// account-lifecycle*.ts), which holds the access token; linking is a trip to the provider that comes back here, with
// `externalError` when it failed. A guest signs in first and comes back here.
import AccountLifecycle from '~/components/settings/AccountLifecycle.vue'
import EmailChangeForm from '~/components/settings/EmailChangeForm.vue'
import PasswordChangeForm from '~/components/settings/PasswordChangeForm.vue'
import SessionList from '~/components/settings/SessionList.vue'
import SettingsScreen from '~/components/settings/SettingsScreen.vue'
import SignInHistory from '~/components/settings/SignInHistory.vue'
import SignInMethods from '~/components/settings/SignInMethods.vue'
import { accountLifecycleApi } from '~/api/account-lifecycle'
import { emailChangeApi } from '~/api/email'
import { externalErrorMessage, externalSignInApi } from '~/api/external-sign-in'
import { identitiesApi } from '~/api/identities'
import { passwordChangeApi } from '~/api/password'
import { sessionsApi, signInsApi } from '~/api/sessions'
import { t } from '../../i18n'

definePageMeta({ settingsNav: true })
useHead({ title: t('settings.account') })

const account = useAccount()
if (!account.value.signedIn) await navigateTo('/auth/sign-in?returnTo=/settings/account', { external: true })

const { $api } = useNuxtApp()
const api = passwordChangeApi()
const email = emailChangeApi()
const sessions = sessionsApi()
const signIns = signInsApi()
const identities = identitiesApi()
const lifecycle = accountLifecycleApi()
const external = externalSignInApi($api, useRuntimeConfig().public.apiBase)
const route = useRoute()
const returnUrl = `${useRequestURL().origin}/settings/account`
const externalError = computed(() => externalErrorMessage(route.query.externalError))
</script>

<template>
  <SettingsScreen :title="t('settings.account')">
    <EmailChangeForm :api="email" />
    <PasswordChangeForm :api="api" />
    <SignInMethods :api="identities" :external="external" :return-url="returnUrl" :error="externalError" />
    <SessionList :api="sessions" />
    <SignInHistory :api="signIns" />
    <AccountLifecycle :api="lifecycle" />
  </SettingsScreen>
</template>
