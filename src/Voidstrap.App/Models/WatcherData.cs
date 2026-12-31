using System.Collections.Generic;

namespace Voidstrap.Models;

internal sealed class WatcherData
{
    public int ProcessId { get; set; }

    public string? LogFile { get; set; }

    public List<int>? AutoclosePids { get; set; }

    public bool JoiningFriend { get; set; }

    public bool JoiningPrivateServer { get; set; }

    public bool JoiningGame { get; set; }

    public MatchmakerPick? MatchmakerPick { get; set; }

    public bool ControllerFeedbackSupported { get; set; }

    public bool Mocktail { get; set; }

    public bool WaitForLinuxRuntime { get; set; }

    public bool HomepageShader { get; set; }
}
