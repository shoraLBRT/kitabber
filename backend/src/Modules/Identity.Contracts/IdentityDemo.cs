namespace Platform.Modules.Identity.Contracts;

/// <summary>What other modules' demo data may rely on (ADR-0009): the demo accounts the Identity seeder writes.</summary>
public static class IdentityDemo
{
    /// <summary>The number of demo accounts; the <c>n</c>-th has the identifier <c>SeedData.Id("account", n)</c>, n from 0.</summary>
    public const int AccountCount = 20;

    /// <summary>The kind of the demo accounts' identifiers in <c>SeedData.Id</c>.</summary>
    public const string AccountKind = "account";

    /// <summary>
    /// The number of the demo account behind the <paramref name="number"/>-th object of a community. A scaled seed
    /// (<c>SeedData.Scale</c>, ADR-0009) repeats the community of <see cref="AccountCount"/> accounts:
    /// <paramref name="community"/> 0 is the one every stand has, the next ones write and react among themselves.
    /// </summary>
    public static int AccountOf(int community, int number) => (community * AccountCount) + (number % AccountCount);
}
