namespace GhostShow.Core.Model;

/// <summary>
/// One of the show's places for sound ("Lobby", "Graveyard"), as VenueMagic's named audio outputs are: audio tracks play
/// on it, and each computer patches it to a sound card or ASIO channels (<see cref="Storage.AudioPatch"/>), so changing
/// the hardware is one change, not one per track. Tracks point at it by <see cref="Id"/>, so renaming it changes nothing else.
/// </summary>
public sealed class AudioOutput
{
    /// <summary>The output every track plays on unless it picks another. It isn't in the show's list, and can't be renamed.</summary>
    public const string MainName = "Main";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Output";
}
