// The RSS feed of a topic (E17-02, ADR-0208): /<topic>/rss.xml.
import { answerRss } from '../../utils/public-files'

export default defineEventHandler((event) =>
  answerRss(event, getRouterParam(event, 'topic', { decode: true })!),
)
