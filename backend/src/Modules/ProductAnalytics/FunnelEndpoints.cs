using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Platform.Analytics;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.ProductAnalytics;

/// <summary>
/// The product analytics (E17-09, ADR-0268). <c>POST /api/v1/analytics/funnel-steps</c> takes one step of the sign-up or
/// publishing funnel from the site's server, which passes it on only with the visitor's «Аналитические» consent and
/// without their session; guests report too, within the platform's limit of writes per address (ADR-0016). The answer is
/// 204 whether the step was kept or not. <c>GET /api/v1/admin/funnels?from=&amp;to=</c> shows the funnels over a period
/// of whole UTC days to an admin (<see cref="Permissions.MetricsView"/>).
/// </summary>
public sealed partial class FunnelEndpoints : IApiEndpoints
{
    private const string _query =
        """
        SELECT funnel, steps, count() AS attempts
        FROM
        (
            SELECT funnel, attempt, arraySort(groupUniqArray(step)) AS steps
            FROM funnel_events FINAL
            WHERE day >= {from:Date} AND day <= {to:Date}
            GROUP BY funnel, attempt
        )
        GROUP BY funnel, steps
        """;

    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/analytics").WithTags("Analytics")
            .MapPost("/funnel-steps", RecordAsync)
            .AllowAnonymous()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .WithName("RecordFunnelStep")
            .WithSummary("Keeps one step of the sign-up or publishing funnel reached by a random attempt id");
        v1.MapGroup("/admin/funnels").WithTags("Admin")
            .MapGet(string.Empty, ReadAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.MetricsView))
            .Produces<FunnelsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetFunnels")
            .WithSummary("Answers the sign-up and publishing funnels over a period of days");
    }

    private static async Task<IResult> RecordAsync(
        FunnelStepInput input, IAnalyticsEvents analytics, TimeProvider time, CancellationToken ct)
    {
        if (FunnelRules.Problems(input) is { Count: > 0 } problems)
        {
            return ApiProblems.Validation(problems);
        }

        if (analytics.Enabled)
        {
            var row = FunnelEventRow.Create(input.Funnel!, input.Step!, input.Attempt!.Value, time.GetUtcNow());
            // The same step of the same attempt is kept once a day: a page shown again does not count it twice.
            await analytics.AppendAsync(
                FunnelEvents.Stream, $"{row.Funnel}:{row.Step}:{row.Attempt:N}:{row.Day:yyyyMMdd}", [row], ct);
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> ReadAsync(
        DateOnly? from,
        DateOnly? to,
        IAnalyticsReader analytics,
        TimeProvider time,
        ILogger<FunnelEndpoints> log,
        CancellationToken ct)
    {
        var period = FunnelRules.Period(from, to, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime));
        if (period.Errors is { } errors)
        {
            return ApiProblems.Validation(errors);
        }

        var attempts = Funnels.All.ToDictionary(
            f => f.Name, _ => new List<KeyValuePair<IReadOnlySet<string>, long>>(), StringComparer.Ordinal);
        var available = analytics.Enabled;
        if (available)
        {
            try
            {
                var rows = await analytics.QueryAsync(
                    _query,
                    new Dictionary<string, string>
                    {
                        ["from"] = period.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        ["to"] = period.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    },
                    ct);
                foreach (var row in rows)
                {
                    if (attempts.TryGetValue(row.GetProperty("funnel").GetString() ?? string.Empty, out var list))
                    {
                        IReadOnlySet<string> steps = row.GetProperty("steps").EnumerateArray()
                            .Select(s => s.GetString() ?? string.Empty).ToHashSet(StringComparer.Ordinal);
                        list.Add(new(steps, Count(row.GetProperty("attempts"))));
                    }
                }
            }
            catch (AnalyticsUnavailableException error)
            {
                LogUnavailable(log, error);
                available = false;
                foreach (var list in attempts.Values)
                {
                    list.Clear();
                }
            }
        }

        return TypedResults.Ok(new FunnelsView(
            period.From,
            period.To,
            available,
            [.. Funnels.All.Select(f => FunnelRules.Count(f, attempts[f.Name]))]));
    }

    private static long Count(JsonElement value) =>
        value.ValueKind == JsonValueKind.String
            ? long.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture)
            : value.GetInt64();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The funnels are unavailable: the analytics database did not answer")]
    private static partial void LogUnavailable(ILogger logger, Exception error);
}
