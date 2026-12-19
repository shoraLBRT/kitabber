using Platform.Api;
using Platform.Configuration;
using Platform.Http;
using Platform.Http.RateLimiting;
using Platform.Messaging;
using Platform.Modules.Achievements;
using Platform.Modules.Blogs;
using Platform.Modules.Comments;
using Platform.Modules.Editor;
using Platform.Modules.FeatureFlags;
using Platform.Modules.Identity.SignIn;
using Platform.Modules.Media;
using Platform.Modules.Messages;
using Platform.Modules.Moderation;
using Platform.Modules.Notifications;
using Platform.Modules.Pages;
using Platform.Modules.Polls;
using Platform.Modules.Posts;
using Platform.Modules.Preferences;
using Platform.Modules.ProductAnalytics;
using Platform.Modules.Reactions;
using Platform.Modules.Search;
using Platform.Realtime;

var builder = WebApplication.CreateBuilder(args);
builder.UseInMemoryStoresForOpenApiBuild();
builder.ConfigurePlatform(ApiSettings.All);
builder.AddApiObservability();
builder.Services.AddPlatformApi();
builder.Services.AddPlatformRateLimiting(builder.Configuration);
builder.AddIdentityModule();
builder.Services.AddEditorModule();
builder.AddBlogsModule();
builder.AddPostsModule();
builder.AddPollsModule();
builder.AddAchievementsModule();
builder.AddCommentsModule();
builder.AddReactionsModule();
builder.AddPreferencesModule();
builder.AddNotificationsModule();
builder.AddMediaModule();
builder.AddSearchModule();
builder.AddFeatureFlagsModule();
builder.AddModerationModule();
builder.AddMessagesModule();
builder.AddPagesModule();
builder.AddProductAnalyticsModule();
builder.Services.AddPlatformMessaging(
    builder.Configuration,
    bus => bus.AddIdentityOutbox().AddBlogsOutbox().AddCommentsOutbox().AddReactionsOutbox().AddPostsOutbox()
        .AddMediaOutbox().AddModerationOutbox().AddAchievementsOutbox());
builder.Services.AddPlatformRealtime(builder.Configuration);

var app = builder.Build();
app.UsePlatformApi();
app.UseAccountRestrictions();
app.MapIdentityEndpoints();
app.MapRealtime();
app.MapApiObservability();

app.Run();

/// <summary>The entry point, visible to the in-process API tests (WebApplicationFactory).</summary>
public partial class Program;
