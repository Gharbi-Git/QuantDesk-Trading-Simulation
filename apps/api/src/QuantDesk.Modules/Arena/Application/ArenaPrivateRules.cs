using QuantDesk.Modules.Arena.Domain;

namespace QuantDesk.Modules.Arena.Application;

/// <summary>Reviewed immutable private-duel presets. Public matchmaking stays on the original ruleset.</summary>
public static class ArenaPrivateRules
{
    public const string DefaultVersion = "arena-pvp-local-v1";
    public static ArenaRules Default() => new(DefaultVersion, 10_000m, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5));
    public static ArenaRules[] Catalog()
    {
        var result = new List<ArenaRules>();
        foreach (var minutes in new[] { 5, 10, 15 })
        foreach (var capital in new[] { 5000, 10000, 25000 })
        {
            var version = minutes == 5 && capital == 10000 ? DefaultVersion :
                FormattableString.Invariant($"arena-pvp-private-v1-{minutes}m-{capital}");
            result.Add(new(version, capital, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(minutes)));
        }
        return result.ToArray();
    }
    public static bool Contains(string? version) => Catalog().Any(r => string.Equals(r.Version, version, StringComparison.Ordinal));
}
