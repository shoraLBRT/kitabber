namespace Platform.Modules.ProductAnalytics;

/// <summary>A funnel and its steps in order (E17-09, ADR-0268).</summary>
/// <param name="Name">The name the site sends and the admin panel shows.</param>
/// <param name="Steps">The steps, first to last.</param>
public sealed record FunnelDefinition(string Name, IReadOnlyList<string> Steps);

/// <summary>
/// The funnels the platform counts (E17-09, ADR-0268). A new step goes to the end of its funnel, a new funnel to the end
/// of the list; the site's list (frontend/api/funnels.ts) and the admin panel's names change in the same PR.
/// </summary>
public static class Funnels
{
    public const string SignUp = "signup";
    public const string Publishing = "publishing";

    public static IReadOnlyList<FunnelDefinition> All { get; } =
    [
        // The registration page opened, the code sent, the address confirmed, the onboarding finished.
        new(SignUp, ["opened", "code-sent", "confirmed", "onboarded"]),
        // The editor of a new post opened, its draft saved on the server, the post published.
        new(Publishing, ["editor-opened", "draft-saved", "published"]),
    ];

    /// <summary>The funnel named <paramref name="name"/>, or <c>null</c>.</summary>
    public static FunnelDefinition? Find(string? name) =>
        All.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
}

/// <summary>One step a visitor reached, as the site reports it.</summary>
/// <param name="Funnel">The funnel: <c>signup</c> or <c>publishing</c>.</param>
/// <param name="Step">A step of that funnel.</param>
/// <param name="Attempt">
/// A random id the browser makes when the funnel starts and forgets when it ends or the tab closes; it links the steps
/// of one attempt and leads to nobody.
/// </param>
public sealed record FunnelStepInput(string? Funnel, string? Step, Guid? Attempt);

/// <summary>The steps of a funnel over a period.</summary>
/// <param name="Funnel">The funnel's name.</param>
/// <param name="Steps">Every step of it, in order, the empty ones too.</param>
public sealed record FunnelView(string Funnel, IReadOnlyList<FunnelStepView> Steps);

/// <summary>One step of a funnel over a period.</summary>
/// <param name="Step">The step's name.</param>
/// <param name="Attempts">Attempts that reached this step and every step before it.</param>
/// <param name="Reached">Attempts that reached this step, whatever came before.</param>
public sealed record FunnelStepView(string Step, long Attempts, long Reached);

/// <summary>The funnels over a period of whole UTC days.</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day, included.</param>
/// <param name="Available">
/// <c>false</c> when the analytics database is off or did not answer: the numbers are zeros, not a measurement.
/// </param>
/// <param name="Funnels">Every funnel, in the order of <see cref="ProductAnalytics.Funnels.All"/>.</param>
public sealed record FunnelsView(DateOnly From, DateOnly To, bool Available, IReadOnlyList<FunnelView> Funnels);

/// <summary>The rules of funnel steps and of counting them (E17-09, ADR-0268).</summary>
public static class FunnelRules
{
    /// <summary>The period when none is asked for, in days.</summary>
    public const int DefaultDays = 30;

    /// <summary>The longest period, in days.</summary>
    public const int MaxDays = 366;

    /// <summary>What is wrong with a reported step; empty when it is a step of a known funnel with an attempt id.</summary>
    public static Dictionary<string, string[]> Problems(FunnelStepInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var funnel = Funnels.Find(input.Funnel);
        if (funnel is null)
        {
            problems["funnel"] = [$"Воронка — одна из: {string.Join(", ", Funnels.All.Select(f => f.Name))}."];
        }
        else if (!funnel.Steps.Contains(input.Step ?? string.Empty, StringComparer.Ordinal))
        {
            problems["step"] = [$"Шаг воронки {funnel.Name} — один из: {string.Join(", ", funnel.Steps)}."];
        }

        if (input.Attempt is not { } attempt || attempt == Guid.Empty)
        {
            problems["attempt"] = ["Нужен случайный идентификатор попытки."];
        }

        return problems;
    }

    /// <summary>
    /// The period of days from <paramref name="from"/> to <paramref name="to"/>: the last <see cref="DefaultDays"/>
    /// days by default, up to <paramref name="today"/>; an error of <c>from</c> or <c>to</c> when it is reversed or
    /// longer than <see cref="MaxDays"/>.
    /// </summary>
    public static (DateOnly From, DateOnly To, Dictionary<string, string[]>? Errors) Period(
        DateOnly? from, DateOnly? to, DateOnly today)
    {
        var last = to ?? today;
        var first = from ?? last.AddDays(1 - DefaultDays);
        if (first > last)
        {
            return (first, last, new() { ["from"] = ["Начало периода позже его конца."] });
        }

        return last.DayNumber - first.DayNumber >= MaxDays
            ? (first, last, new() { ["to"] = [$"Период — не длиннее {MaxDays} дней."] })
            : (first, last, null);
    }

    /// <summary>
    /// The steps of <paramref name="funnel"/> from the attempts of a period: each key of <paramref name="attempts"/> is
    /// the set of steps one or more attempts reached, its value how many attempts did. A step counts an attempt in
    /// <see cref="FunnelStepView.Attempts"/> only when the attempt reached every step before it as well, so the numbers
    /// never grow down the funnel; <see cref="FunnelStepView.Reached"/> counts it whatever came before.
    /// </summary>
    public static FunnelView Count(FunnelDefinition funnel, IEnumerable<KeyValuePair<IReadOnlySet<string>, long>> attempts)
    {
        ArgumentNullException.ThrowIfNull(funnel);
        ArgumentNullException.ThrowIfNull(attempts);
        var strict = new long[funnel.Steps.Count];
        var reached = new long[funnel.Steps.Count];
        foreach (var (steps, count) in attempts)
        {
            var chain = true;
            for (var i = 0; i < funnel.Steps.Count; i++)
            {
                var has = steps.Contains(funnel.Steps[i]);
                chain &= has;
                if (has)
                {
                    reached[i] += count;
                }

                if (chain)
                {
                    strict[i] += count;
                }
            }
        }

        return new FunnelView(
            funnel.Name,
            [.. funnel.Steps.Select((step, i) => new FunnelStepView(step, strict[i], reached[i]))]);
    }
}
