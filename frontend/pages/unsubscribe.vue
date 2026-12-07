<script setup lang="ts">
// The link «Отписаться» of the mails (E12-08, FR-NOTIFY, ADR-0214) at /unsubscribe?token=…, without a sign-in. Opening it
// changes nothing; the button does. The address holds a personal token, so the page sends no referrer, is kept by no
// cache and is closed to search engines (utils/indexing.ts).
import UnsubscribeForm from '~/components/notifications/UnsubscribeForm.vue'
import { unsubscribeApi } from '~/api/unsubscribe'
import { t } from '../i18n'

useHead({ title: t('unsubscribe.title') })

const event = useRequestEvent()
if (event) {
  event.node.res.setHeader('referrer-policy', 'no-referrer')
  event.node.res.setHeader('cache-control', 'private, no-store')
}

const { $api } = useNuxtApp()
const api = unsubscribeApi($api)
const { token } = useRoute().query
</script>

<template>
  <UnsubscribeForm :api="api" :token="typeof token === 'string' ? token : ''" />
</template>
