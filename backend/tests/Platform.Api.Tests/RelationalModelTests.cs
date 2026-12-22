using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Platform.Persistence;
using Platform.Testing.Api;

namespace Platform.Api.Tests;

/// <summary>
/// #363: the first two requests after a start could race for the relational model of a context, and one got a 500. The
/// model is safe when it comes out with the relational model built: there is nothing left to build on first use.
/// </summary>
public sealed class RelationalModelTests
{
    [Fact]
    public void EveryModuleModelComesWithItsRelationalModelBuilt()
    {
        using var api = new PlatformApiFactory();
        using var scope = api.Services.CreateScope();
        var contexts = scope.ServiceProvider.GetServices<ModuleDatabase>().Select(m => m.ContextType).ToList();

        Assert.NotEmpty(contexts);
        Assert.All(contexts, type =>
        {
            var db = (DbContext)scope.ServiceProvider.GetRequiredService(type);
            AssertBuilt(db.Model);
            // The migrator compares this one with the last migration.
            AssertBuilt(db.GetService<IDesignTimeModel>().Model);
        });
    }

    private static void AssertBuilt(IModel model)
    {
        Assert.NotNull(model.FindRuntimeAnnotationValue("Relational:RelationalModel"));
        Assert.Null(model.FindRuntimeAnnotationValue("Relational:RelationalModelFactory"));
    }
}
