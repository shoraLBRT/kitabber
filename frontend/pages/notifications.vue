<script setup lang="ts">
// «Уведомления» (E12-02, FR-NOTIFY, ADR-0093, docs/ui/notifications.md) at /notifications: the whole feed in the
// central column, the screen of the phone's «Уведомления» tab. The list is read in the browser through the site's
// server (server/routes/bff/notifications*.ts, ADR-0018) and marks the shown rows read, which lowers the counter of the
// bell and of the tab. A guest signs in first and comes back here. Above the feed, «Push-уведомления» turns browser
// push on and off for this browser (E12-06, ADR-0200). «Настроить» opens the events and channels (E12-05, ADR-0212).
import NotificationList from '~/components/notifications/NotificationList.vue'
import PushToggle from '~/components/notifications/PushToggle.vue'
import { notificationsApi } from '~/api/notifications'
import { pushApi } from '~/api/push'
import { browserPush } from '~/composables/usePushSubscription'
import { unreadNotificationsKey } from '~/composables/useUnreadNotifications'
import { t } from '../i18n'

useHead({ title: t('common.notifications') })

const account = useAccount()
if (!account.value.signedIn) await navigateTo('/auth/sign-in?returnTo=/notifications', { external: true })

const api = notificationsApi()
const push = pushApi()
// The browser's push is read only once the page is in the browser.
const browser = import.meta.client ? browserPush() : null
const { data: unread } = useNuxtData<number>(unreadNotificationsKey)
</script>

<template>
  <section class="notifications-page" aria-labelledby="notifications-title" data-testid="notifications-page">
    <header class="notifications-page__header">
      <h1 id="notifications-title" class="notifications-page__title">{{ t('common.notifications') }}</h1>
      <NuxtLink to="/settings/notifications" class="notifications-page__settings">
        {{ t('notifications.configure') }}
      </NuxtLink>
    </header>
    <ClientOnly>
      <PushToggle :api="push" :browser="browser" />
    </ClientOnly>
    <NotificationList :api="api" @unread="unread = $event" />
  </section>
</template>

<style scoped>
.notifications-page {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.notifications-page__header {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  padding: 0 var(--space-5);
}

.notifications-page__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.notifications-page__settings {
  display: flex;
  align-items: center;
  min-height: var(--size-touch);
  color: var(--color-accent);
}
</style>
