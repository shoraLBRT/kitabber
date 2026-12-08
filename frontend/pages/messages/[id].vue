<script setup lang="ts">
// A dialog (E13-03, FR-MSG, ADR-0203) at /messages/{id}: its screen in the central column, read and written in the
// browser through the site's server (server/routes/bff/dialogs/, ADR-0018), live through the realtime channel. Opening
// it marks the dialog read, and the answer's number goes to the counter of «Сообщения». A guest signs in first and
// comes back here. A wide screen keeps the left menu and the right column, the dialog takes the central column in
// place of the list; a phone gives the dialog its whole screen, with «назад» to the list (E13-10, ADR-0205).
//
// /messages/with/{blog} (#610, ADR-0219) is the same page for writing to a blog's owner: the alias names the blog by the
// same param, as an alias has to. Once the dialog is known its address takes the place of that one in the history, so
// «Назад» leads to the blog, and the screen stays as it is, with what is typed and being sent.
import DialogScreen from '~/components/messages/DialogScreen.vue'
import { dialogApi } from '~/api/messages'
import { t } from '../../i18n'

definePageMeta({
  fullscreen: true,
  alias: '/messages/with/:id',
  key: 'dialog',
  // The screen scrolls itself; the address that changes under an open one moves nothing.
  scrollToTop: (_to, from) => !from.path.startsWith('/messages/with/'),
})

useHead({ title: t('messages.dialog.title') })

const route = useRoute()
const router = useRouter()

/** Whom the address names: a dialog, or the blog of the person to write to. */
function shownAt() {
  const id = String(route.params.id ?? '')
  return route.path.startsWith('/messages/with/')
    ? { key: `with/${id}`, dialogId: null, blog: id }
    : { key: id, dialogId: id, blog: null }
}

const shown = ref(shownAt())
let opened: string | null = null
watch(
  () => route.path,
  () => {
    // The dialog the open screen has found or made: only the address is new.
    if (opened === null || route.path !== `/messages/${opened}`) shown.value = shownAt()
    opened = null
  },
)

function onOpened(dialogId: string) {
  opened = dialogId
  void router.replace(`/messages/${dialogId}`)
}

const account = useAccount()
if (!account.value.signedIn)
  await navigateTo(`/auth/sign-in?returnTo=${encodeURIComponent(route.path)}`, {
    external: true,
  })

const api = dialogApi()
const channel = useRealtime()
const { set } = useUnreadMessages()
</script>

<template>
  <section class="dialog-page" data-testid="dialog-page">
    <ClientOnly>
      <DialogScreen
        :key="shown.key"
        :api="api"
        :dialog-id="shown.dialogId"
        :blog="shown.blog"
        :channel="channel"
        @read="set"
        @opened="onOpened"
      />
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
