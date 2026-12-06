using Visualedizer.Core;

namespace Visualedizer.Engine;

public static class CueScheduler
{
    public static Cue? Evaluate(IReadOnlyList<Cue> cues, double position)
    {
        Cue? active = null;
        foreach (var cue in cues)
        {
            // Later entries win ties, matching the timeline's stable start-time ordering.
            if (cue.IsActiveAt(position) && (active is null || cue.Time >= active.Time))
                active = cue;
        }
        return active;
    }
}
