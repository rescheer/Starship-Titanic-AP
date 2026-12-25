namespace StarshipTitanicAp;

/// <summary>Decides when the client looks for the game by itself, and what it says about it. It looks only while
/// connected to AP: a client left open would otherwise attach to a vanilla game and refuse its loads and saves.</summary>
internal sealed class AutoAttach
{
    /// <summary>Failed attempts in a row before one is reported. A game that's just starting can refuse the first.</summary>
    internal const int FailuresBeforeReport = 3;

    private readonly int _intervalTicks;
    private int _ticks;
    private bool _paused;
    private AttachResult? _lastResult;
    private int _repeats;

    public AutoAttach(int intervalTicks)
    {
        _intervalTicks = intervalTicks;
    }

    /// <summary>The player clicked Detach, so the game is left alone until <see cref="Resume"/>.</summary>
    public void Pause() => _paused = true;

    /// <summary>The player clicked Attach, or the client connected to AP.</summary>
    public void Resume()
    {
        _paused = false;
        _ticks = 0;
    }

    /// <summary>Call on every tick the client isn't attached. Whether to try now.</summary>
    public bool IsDue(bool connected)
    {
        if (!connected || _paused)
        {
            _ticks = 0;
            return false;
        }
        if (_ticks++ % _intervalTicks != 0)
            return false;
        return true;
    }

    /// <summary>Takes an attempt's result, and returns whether to tell the player about it. A game that isn't running is
    /// never worth a line, and the rest get one each until the result changes.</summary>
    public bool ShouldReport(AttachResult result)
    {
        _repeats = result == _lastResult ? _repeats + 1 : 1;
        _lastResult = result;
        return result switch
        {
            AttachResult.Attached => true,
            AttachResult.AllTaken => _repeats == 1,
            AttachResult.Failed => _repeats == FailuresBeforeReport,
            _ => false,
        };
    }
}
