using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Platform.Http;
using Platform.Http.Problems;
using Platform.Modules.Identity.Contracts;

namespace Platform.Modules.Moderation;

/// <summary>
/// The platform's metrics of the admin panel (E15-14, ADR-0199): <c>GET /api/v1/admin/metrics?from=&amp;to=</c> answers
/// the registrations, the posts, the review queue's load and the moderation's reaction time over a period of whole UTC
/// days (dates <c>YYYY-MM-DD</c>, both inclusive; by default the last 30 days), in total and by day. An admin's
/// (<see cref="Permissions.MetricsView"/>).
/// </summary>
public sealed class PlatformMetricsEndpoints : IApiEndpoints
{
    public void MapV1(IEndpointRouteBuilder v1)
    {
        v1.MapGroup("/admin/metrics").WithTags("Admin")
            .MapGet(string.Empty, ReadAsync)
            .RequireAuthorization(Permissions.Policy(Permissions.MetricsView))
            .Produces<PlatformMetricsView>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithName("GetPlatformMetrics")
            .WithSummary("Answers the registrations, posts, review load and moderation reaction time over a period of days");
    }

    private static async Task<IResult> ReadAsync(
        DateOnly? from, DateOnly? to, PlatformMetrics metrics, CancellationToken ct)
    {
        var period = PlatformMetrics.Period(from, to, metrics.Today());
        if (period.Errors is { } errors)
        {
            return ApiProblems.Validation(errors);
        }

        return TypedResults.Ok(await metrics.ReadAsync(period.From, period.To, ct));
    }
}
