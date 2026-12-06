<script setup lang="ts">
// A dialog (E13-03, FR-MSG, ADR-0203) at /messages/{id}: its screen in the central column, read and written in the
// browser through the site's server (server/routes/bff/dialogs/, ADR-0018), live through the realtime channel. Opening
// it marks the dialog read, and the answer's number goes to the counter of «Сообщения». A guest signs in first and
// comes back here. A wide screen keeps the left menu and the right column, the dialog takes the central column in
// place of the list; a phone gives the dialog its whole screen, with «назад» to the list (E13-10, ADR-0205).
import DialogScreen from '~/components/messages/DialogScreen.vue'
import { dialogApi } from '~/api/messages'
import { t } from '../../i18n'

definePageMeta({ fullscreen: true })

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

<style scoped>
/* A phone's full screen (E13-10, ADR-0205): the dialog fills it, the composer stays at its bottom edge. */
@media (max-width: 924px) {
  .dialog-page {
    display: flex;
    flex-direction: column;
    min-height: calc(100dvh - env(safe-area-inset-top) - env(safe-area-inset-bottom));
  }

  .dialog-page > :deep(.dialog) {
    flex: 1;
    padding-top: var(--space-2);
  }

  .dialog-page :deep(.dialog__composer) {
    position: sticky;
    bottom: 0;
    margin-top: auto;
    padding-top: var(--space-2);
    padding-bottom: calc(var(--space-2) + env(safe-area-inset-bottom));
    background: var(--color-background);
  }
}
</style>
