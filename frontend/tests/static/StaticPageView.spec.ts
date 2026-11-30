// Acceptance of E15-15 (#169, ADR-0178): a static page shows its text in headings, paragraphs and lists, drawn as text
// and never as HTML; the placeholder while no text is saved, a skeleton while it loads and «Повторить» when it failed.
// The menu and the footer of the right column link every static page.
import { readFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import StaticPageView from '../../components/static/StaticPageView.vue'
import ShellAside from '../../components/shell/ShellAside.vue'
import ShellFooter from '../../components/shell/ShellFooter.vue'
import brand from '../../../brand/brand.json'
import {
  isStaticPageSlug,
  loadStaticPage,
  staticPageBlocks,
  staticPageSlugs,
  type StaticPage,
} from '../../api/static-pages'
import type { ApiClient } from '../../api/client'
import { serviceNav, staticNav, staticNavLabel } from '../../utils/navigation'
import { global } from '../shell/fixtures'

const frontend = join(dirname(fileURLToPath(import.meta.url)), '..', '..')

const page = (over: Partial<StaticPage> = {}): StaticPage => ({
  slug: 'rules',
  title: 'Правила сайта',
  body: '## Общее\nВведение\n\nПервая строка\nвторая строка\n\n- раз\n- два',
  revision: 2,
  updatedAt: '2026-11-30T10:00:00Z',
  placeholder: false,
  ...over,
})

describe('staticPageBlocks', () => {
  it('splits the text by empty lines into headings, paragraphs with their line breaks and lists', () => {
    expect(
      staticPageBlocks(
        '## Общее\nВведение\n\nПервая строка\r\nвторая строка\n\n\n- раз\n- два\n\n-не список',
      ),
    ).toEqual([
      { kind: 'heading', text: 'Общее' },
      { kind: 'paragraph', lines: ['Введение'] },
      { kind: 'paragraph', lines: ['Первая строка', 'вторая строка'] },
      { kind: 'list', items: ['раз', 'два'] },
      { kind: 'paragraph', lines: ['-не список'] },
    ])
    expect(staticPageBlocks('  \n\n ')).toEqual([])
  })
})

describe('loadStaticPage', () => {
  it('gives the page, and an error when the API fails or gives nothing', async () => {
    const answer = (data: unknown) => ({ GET: async () => ({ data }) }) as unknown as ApiClient
    expect(await loadStaticPage(answer(page()), 'rules')).toEqual({ status: 'found', page: page() })
    expect(await loadStaticPage(answer(undefined), 'rules')).toEqual({ status: 'error' })
    const broken = {
      GET: async () => {
        throw new Error('down')
      },
    } as unknown as ApiClient
    expect(await loadStaticPage(broken, 'rules')).toEqual({ status: 'error' })
    expect(isStaticPageSlug('privacy')).toBe(true)
    expect(isStaticPageSlug('terms')).toBe(false)
  })
})

describe('StaticPageView', () => {
  const mountView = (props: Record<string, unknown>) =>
    mount(StaticPageView, {
      props: { fallbackTitle: 'Правила', state: 'loading' as const, ...props },
      global,
    })

  it('shows the title, the date of the last edit and the text as text, never as HTML', () => {
    const wrapper = mountView({ state: 'found', page: page({ body: '<b>жирный</b>\n\n- раз' }) })

    expect(wrapper.get('h1').text()).toBe('Правила сайта')
    expect(wrapper.get('[data-testid="static-page-updated"]').text()).toContain('2026')
    expect(wrapper.find('b').exists()).toBe(false)
    expect(wrapper.get('.static-page__paragraph').text()).toBe('<b>жирный</b>')
    expect(wrapper.findAll('li').map((li) => li.text())).toEqual(['раз'])
  })

  it('draws headings, paragraphs with line breaks and lists', () => {
    const wrapper = mountView({ state: 'found', page: page() })

    expect(wrapper.get('h2').text()).toBe('Общее')
    expect(wrapper.findAll('.static-page__paragraph br')).toHaveLength(1)
    expect(wrapper.findAll('li')).toHaveLength(2)
  })

  it('shows the placeholder as the quiet empty state while no text is saved', () => {
    const wrapper = mountView({
      state: 'found',
      page: page({ placeholder: true, body: 'Текст готовится.', revision: 0, updatedAt: null }),
    })

    expect(wrapper.get('[data-testid="static-page-placeholder"]').text()).toBe('Текст готовится.')
    expect(wrapper.find('[data-testid="static-page-updated"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="static-page-body"]').exists()).toBe(false)
  })

  it('shows skeletons while loading and «Повторить» when the page failed', async () => {
    const loading = mountView({ state: 'loading' })
    expect(loading.get('h1').text()).toBe('Правила')
    expect(loading.get('article').attributes('aria-busy')).toBe('true')
    expect(loading.find('[data-testid="static-page-loading"]').exists()).toBe(true)

    const failed = mountView({ state: 'error' })
    expect(failed.find('[role="alert"]').exists()).toBe(true)
    await failed.get('button').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })
})

describe('the links of the static pages', () => {
  it('are in the menu and in the footer of the right column, each at /<slug> with a page of its own', () => {
    const paths = staticPageSlugs.map((slug) => `/${slug}`)
    expect(staticNav.map((item) => item.to)).toEqual(paths)
    expect(serviceNav.map((item) => item.to)).toEqual(expect.arrayContaining(paths))
    expect(staticNavLabel('privacy')).toBe('Конфиденциальность')

    const footer = mount(ShellFooter, { global })
    expect(footer.findAll('a').map((a) => a.attributes('href'))).toEqual(paths)
    expect(footer.text()).toContain(brand.name)
    expect(mount(ShellAside, { global }).find('[data-testid="shell-footer"]').exists()).toBe(true)

    for (const slug of staticPageSlugs) {
      const source = readFileSync(join(frontend, 'pages', `${slug}.vue`), 'utf8')
      expect(source).toContain(`<StaticPageScreen slug="${slug}" />`)
    }
  })
})
