// The RSS feed of a personal blog (E17-02, ADR-0208): /u/<nickname>/rss.xml.
import { answerRss } from '../../../utils/public-files'

export default defineEventHandler((event) =>
  answerRss(event, getRouterParam(event, 'blog', { decode: true })!),
)
