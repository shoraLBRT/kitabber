<script setup lang="ts">
// «Обжалование решений» at /appeals (E15-21, FR-MOD, ADR-0192): the person's sanctions and bans that hold, each
// appealed once to another moderator. A notification of a moderator's decision leads here. The list goes through the
// site's server (server/routes/bff/appeals*.ts), which holds the access token; a guest signs in first and comes back.
import AppealList from '~/components/appeals/AppealList.vue'
import { appealsApi } from '~/api/appeals'
import { t } from '../i18n'

useHead({ title: t('appeals.title') })

const account = useAccount()
if (!account.value.signedIn) await navigateTo('/auth/sign-in?returnTo=/appeals', { external: true })

const api = appealsApi()
</script>

<template>
  <div class="appeals-page">
    <AppealList :api="api" />
  </div>
</template>

<style scoped>
.appeals-page {
  padding: var(--space-5);
}
</style>
