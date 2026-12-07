<script setup lang="ts">
// «Уведомления» of the settings (E04-08, E12-05, FR-NOTIFY, docs/ui/settings.md, ADR-0212) at /settings/notifications:
// the table «событие × канал». It is read and saved through the site's server (server/routes/bff/notifications/
// settings.*.ts), which holds the access token. A guest signs in first and comes back here.
import NotificationSettingsForm from '~/components/settings/NotificationSettingsForm.vue'
import SettingsScreen from '~/components/settings/SettingsScreen.vue'
import { notificationSettingsApi } from '~/api/notification-settings'
import { t } from '../../i18n'

definePageMeta({ settingsNav: true })
useHead({ title: t('settings.notifications') })

const account = useAccount()
if (!account.value.signedIn)
  await navigateTo('/auth/sign-in?returnTo=/settings/notifications', { external: true })

const api = notificationSettingsApi()
</script>

<template>
  <SettingsScreen :title="t('settings.notifications')" testid="settings-notifications">
    <NotificationSettingsForm :api="api" />
  </SettingsScreen>
</template>
