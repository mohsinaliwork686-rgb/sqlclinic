namespace SqlClinic.EfCore;

public sealed class NPlusOneOptions
{
    /// <summary>A shape run at least this many times in one scope is a finding. Five by default.</summary>
    public int MinRepeats { get; set; } = 5;

    /// <summary>How many finished scopes the detector keeps for <see cref="NPlusOneDetector.RecentScopes"/>.</summary>
    public int KeepScopes { get; set; } = 200;
}
