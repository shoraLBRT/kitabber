<script setup lang="ts">
// «Сообщения» (E13-02, FR-MSG, ADR-0202) at /messages: the list of the person's dialogs in the central column, the
// screen of the left menu's item and of the phone's «Сообщения» tab, both carrying the unread counter. The list is read
// in the browser through the site's server (server/routes/bff/dialogs*.ts, ADR-0018). A guest signs in first and comes
// back here. A row opens the dialog at /messages/{id} (E13-03) in its place: the
// list and a dialog take the central column one at a time, the phone's dialog its whole screen (E13-10, ADR-0205).
import DialogList from '~/components/messages/DialogList.vue'
import { dialogsApi } from '~/api/messages'
import { t } from '../../i18n'

useHead({ title: t('nav.messages') })

const account = useAccount()
if (!account.value.signedIn) await navigateTo('/auth/sign-in?returnTo=/messages', { external: true })

const api = dialogsApi()
const channel = useRealtime()
</script>

<template>
  <section class="messages-page" aria-labelledby="messages-title" data-testid="messages-page">
    <h1 id="messages-title" class="messages-page__title">{{ t('nav.messages') }}</h1>
    <ClientOnly>
      <DialogList :api="api" :channel="channel" />
    </ClientOnly>
  </section>
</template>

<style scoped>
.messages-page {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.messages-page__title {
  margin: 0;
  padding: 0 var(--space-5);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}
</style>
