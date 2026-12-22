using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Platform.Persistence;

/// <summary>
/// Builds the relational model of a context together with its model (#363). EF Core 10 leaves it to the first use, and
/// that is not safe between threads: <c>GetRelationalModel</c> looks for the built model and then for its factory, and a
/// thread that built it in between has removed the factory. The slower one fails with "The model must be finalized
/// and its runtime dependencies must be initialized", so of two requests that came first after a start one got a 500.
/// EF Core initializes a model under a lock, before any other thread can see it.
/// </summary>
internal sealed class EagerRelationalModelInitializer(
    ModelRuntimeInitializerDependencies dependencies, RelationalModelRuntimeInitializerDependencies relationalDependencies)
    : RelationalModelRuntimeInitializer(dependencies, relationalDependencies)
{
    // The model queries and saves use, kept on the full (design-time) one: CoreAnnotationNames.ReadOnlyModel, which EF
    // Core keeps internal. RelationalModelTests fails if an update renames it.
    private const string _runtimeModel = "ReadOnlyModel";

    public override IModel Initialize(
        IModel model, bool designTime = true, IDiagnosticsLogger<DbLoggerCategory.Model.Validation>? validationLogger = null)
    {
        var initialized = base.Initialize(model, designTime, validationLogger);
        _ = initialized.GetRelationalModel();
        _ = (initialized.FindRuntimeAnnotationValue(_runtimeModel) as IModel)?.GetRelationalModel();
        return initialized;
    }
}
