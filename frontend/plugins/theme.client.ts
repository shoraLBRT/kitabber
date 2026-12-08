// The theme in the browser (E02-08, ADR-0210): a page rendered with the account's theme hydrates with the same one, and
// a choice made in another tab holds here too. The reading font and size the page came with are the choice (ADR-0230).
import { applyReading } from '~/composables/useReading'
import { followOtherTabs, startWithTheme } from '~/composables/useTheme'

export default defineNuxtPlugin(() => {
  const rendered = useRenderedTheme().value
  if (rendered) startWithTheme(rendered)
  const reading = useRenderedReading().value
  if (reading) applyReading(reading)
  followOtherTabs()
})
