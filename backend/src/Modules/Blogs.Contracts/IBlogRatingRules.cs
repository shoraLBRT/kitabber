namespace Platform.Modules.Blogs.Contracts;

/// <summary>Who and what the rating of blogs leaves out (E14-04, ADR-0206).</summary>
/// <param name="Owners">The owners of the personal blogs that take no places: hidden, frozen and erased profiles.</param>
/// <param name="Topics">The topics the administration hid: the posts in them count for nobody.</param>
public sealed record BlogRatingExclusions(IReadOnlyCollection<Guid> Owners, IReadOnlyCollection<Guid> Topics);

/// <summary>
/// What the rating of blogs (E14-04, ADR-0206) asks the Blogs module, for the workers host too: answered over the schema
/// <c>blogs</c> alone, with no pictures.
/// </summary>
public interface IBlogRatingRules
{
    /// <summary>The blogs and topics the rating leaves out, as they are now.</summary>
    Task<BlogRatingExclusions> ExclusionsAsync(CancellationToken cancellationToken);
}
