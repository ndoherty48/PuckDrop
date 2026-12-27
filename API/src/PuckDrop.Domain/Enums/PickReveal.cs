namespace PuckDrop.Domain.Enums;

/// <summary>
/// When a poll's picks become visible to every player. Never while picks can still change.
/// </summary>
public enum PickReveal
{
    /// <summary>Once the poll is scored. Also what a poll stored without a setting means.</summary>
    AfterScoring,

    /// <summary>At the deadline, or as soon as an admin closes voting early.</summary>
    WhenVotingCloses
}
