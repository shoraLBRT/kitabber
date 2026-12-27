import { expect, test } from '@playwright/test'
import { noSideScroll, signInAs } from './session'

// «Обжалования» (#180, ADR-0192) in both profiles, against the fake platform (e2e/fake-platform.mjs): a moderator reads
// the appeals that wait, overturns one with an answer to the author and upholds the other, and finds the decision in
// the journal. That the moderator who decided does not see the
// appeal, that the outcome lifts the decision and that the author is told is the backend's (AppealApiTests); the
// author's page is the site's e2e (frontend/e2e/appeals.spec.ts).
test('модератор рассматривает обжалования: отменяет одно решение и оставляет другое', async ({ page }) => {
  const errors = await signInAs(page, 'admin')
  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Обжалования' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Обжалования' })).toBeVisible()

  const entries = page.getByTestId('appeals').getByRole('listitem')
  await expect(entries).toHaveCount(2)
  const first = entries.first()
  await expect(first).toContainText('Снят с публикации')
  await expect(first).toContainText('Причина: Спам и обман')
  await expect(first).toContainText('Это обзор, а не реклама')
  await noSideScroll(page)

  await first.getByLabel('Ответ автору').fill('Ошиблись, простите')
  await first.getByRole('button', { name: 'Отменить решение' }).click()
  await expect(page.getByRole('status')).toContainText('Решение отменено')
  await expect(entries).toHaveCount(1)
  await entries.first().getByRole('button', { name: 'Оставить в силе' }).click()
  await expect(page.getByText('Обжалований нет.')).toBeVisible()

  await page.getByRole('navigation', { name: 'Разделы' }).getByRole('link', { name: 'Журнал' }).click()
  const journal = page.getByTestId('moderation-journal').getByRole('listitem')
  await expect(journal.first()).toContainText('Обжалование · решение оставлено в силе')
  await expect(journal.nth(1)).toContainText('Обжалование · решение отменено')
  expect(errors).toEqual([])
})
