import { describe, expect, it } from 'vitest'
import { RateBudget } from '../server/utils/rate-budget'

// The previews of formulas (server/routes/bff/formula.post.ts) are drawn within a budget of a person and a minute.
describe('RateBudget', () => {
  it('refuses what goes over the budget and gives a new one the next minute', () => {
    let now = 120_000
    const budget = new RateBudget(100, () => now)

    expect(budget.take('anna', 60)).toBe(true)
    expect(budget.take('anna', 50)).toBe(false)
    // A refusal costs nothing, so a smaller request still fits.
    expect(budget.take('anna', 40)).toBe(true)
    expect(budget.take('anna', 1)).toBe(false)
    now += 59_000
    expect(budget.take('anna', 1)).toBe(false)
    expect(budget.retryAfter()).toBe(1)
    now += 1_000
    expect(budget.take('anna', 100)).toBe(true)
  })

  it('counts every person apart', () => {
    const budget = new RateBudget(100, () => 0)

    expect(budget.take('anna', 100)).toBe(true)
    expect(budget.take('boris', 100)).toBe(true)
  })
})
