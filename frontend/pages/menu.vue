<script setup lang="ts">
// "Меню" screen (E02-06, docs/ui/README.md): opened from the bottom bar of the phone shell, it replaces the left
// column. On wide screens the left menu shows the same items, so the screen simply repeats them there.
import { t } from '~/i18n'

useHead({ title: t('nav.menu') })
const route = useRoute()
const user = useShellUser()
const { topics } = useTopicMenu()
const { href: signInHref, open: openSignIn } = useSignInLink()
</script>

<template>
  <ShellMenuScreen
    :current-path="route.path"
    :user="user"
    :topics="topics"
    :sign-in-href="signInHref"
    @logout="signOut"
    @sign-in="openSignIn"
  />
</template>
