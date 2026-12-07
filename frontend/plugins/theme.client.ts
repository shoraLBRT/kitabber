// The theme in the browser (E02-08, ADR-0210): a page rendered with the account's theme hydrates with the same one, and
// a choice made in another tab holds here too.
import { followOtherTabs, startWithTheme } from '~/composables/useTheme'

export default defineNuxtPlugin(() => {
  const rendered = useRenderedTheme().value
  if (rendered) startWithTheme(rendered)
  followOtherTabs()
})
