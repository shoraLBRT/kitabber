<script setup lang="ts">
// A dialog (E13-03, FR-MSG, ADR-0203) at /messages/{id}: its screen in the central column, read and written in the
// browser through the site's server (server/routes/bff/dialogs/, ADR-0018), live through the realtime channel. Opening
// it marks the dialog read, and the answer's number goes to the counter of «Сообщения». A guest signs in first and
// comes back here. The two-pane layout on a wide screen and the full screen on a phone come with #194.
import DialogScreen from '~/components/messages/DialogScreen.vue'
import { dialogApi } from '~/api/messages'
import { t } from '../../i18n'

useHead({ title: t('messages.dialog.title') })

const route = useRoute()
const id = computed(() => String(route.params.id ?? ''))
const account = useAccount()
if (!account.value.signedIn)
  await navigateTo(`/auth/sign-in?returnTo=${encodeURIComponent(`/messages/${id.value}`)}`, {
    external: true,
  })

const api = dialogApi()
const channel = useRealtime()
const { set } = useUnreadMessages()
</script>

<template>
  <section class="dialog-page" data-testid="dialog-page">
    <ClientOnly>
      <DialogScreen :key="id" :api="api" :dialog-id="id" :channel="channel" @read="set" />
    </ClientOnly>
  </section>
</template>
