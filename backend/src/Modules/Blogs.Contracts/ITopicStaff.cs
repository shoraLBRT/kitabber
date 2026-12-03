namespace Platform.Modules.Blogs.Contracts;

/// <summary>
/// Who runs a topic (E11-09, ADR-0186): its owner and the moderators the owner appointed (E11-12, ADR-0121). The
/// Moderation module asks it before a topic moderator removes a post from the topic or pins one in it.
/// </summary>
public interface ITopicStaff
{
    /// <summary>
    /// Whether <paramref name="accountId"/> owns the topic <paramref name="topicId"/> or moderates it; <c>false</c> for
    /// a personal blog, a blog that does not exist and anyone else.
    /// </summary>
    Task<bool> IsStaffAsync(Guid topicId, Guid accountId, CancellationToken cancellationToken);
}
