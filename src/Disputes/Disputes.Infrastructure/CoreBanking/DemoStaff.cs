namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// The demo's fictional staff, as the gateway's persona picker signs them in: two consultants and a supervisor. Their
/// ids appear only in demo data, so naming them in the workbench can never mislabel a real person.
/// </summary>
public static class DemoStaff
{
    public static readonly Guid Lerato = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a001");
    public static readonly Guid Sipho = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a002");
    public static readonly Guid Johan = Guid.Parse("0193f1a2-5a1e-7000-8000-00000000b001");

    /// <summary>First names by id, for the workbench's timeline.</summary>
    public static IReadOnlyDictionary<Guid, string> Names { get; } = new Dictionary<Guid, string>
    {
        [Lerato] = "Lerato",
        [Sipho] = "Sipho",
        [Johan] = "Johan",
    };
}
