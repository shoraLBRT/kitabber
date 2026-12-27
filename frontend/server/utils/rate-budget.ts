/**
 * How much work one person may ask of the site's server in a minute. Counted in this process alone: every instance of
 * the site guards its own processor, so nothing shared is needed. The API's own limits are the backend's (ADR-0263).
 */
export class RateBudget {
  private readonly spent = new Map<string, number>()
  private window = 0

  constructor(
    private readonly perMinute: number,
    private readonly now: () => number = Date.now,
  ) {}

  /** Takes `cost` from the person's budget of this minute; false, and nothing taken, when it is not enough. */
  take(person: string, cost: number): boolean {
    const window = Math.floor(this.now() / 60_000)
    // Another minute forgets everybody: the map holds only those who asked in this one.
    if (window !== this.window) {
      this.spent.clear()
      this.window = window
    }
    const spent = (this.spent.get(person) ?? 0) + cost
    if (spent > this.perMinute) return false
    this.spent.set(person, spent)
    return true
  }

  /** Whole seconds until the budget is full again. */
  retryAfter(): number {
    return Math.ceil((60_000 - (this.now() % 60_000)) / 1000)
  }
}
