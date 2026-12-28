namespace TestNotes.DocumentCore;

/// <summary>
/// ON-I2-C2: interpolate the proportion of previously recorded ink samples over
/// the real stroke's START/END duration. Samples have no individual timestamps,
/// so progression is uniformly estimated, NEVER measured pen-tip timing.
/// Legacy strokes without InkReplayMetadata appear only at completion.
/// </summary>
public sealed record AudioInkProgressItem(AudioInkPlaybackCue Cue, int VisibleSamples,
    int TotalSamples, bool EstimatedSampleTiming);

public sealed record AudioInkProgressFrame(Guid PageId, long PositionMilliseconds,
    int LatestCompletedCueIndex, IReadOnlyList<AudioInkProgressItem> VisibleInk)
{
    public bool UsesEstimatedSampleTiming => VisibleInk.Any(i => i.EstimatedSampleTiming);
}

public sealed class AudioInkProgressPlan
{
    private readonly AudioInkPlaybackPlan _plan;
    private readonly IReadOnlyList<Segment> _segments;
    private sealed record Segment(AudioInkPlaybackCue Cue, long Start, int Samples, bool Interpolate);
    private AudioInkProgressPlan(AudioInkPlaybackPlan plan, IReadOnlyList<Segment> segments)
    {
        _plan=plan;
        _segments=segments;
    }
    public static AudioInkProgressPlan Create(AudioInkPlaybackPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var segments=new List<Segment>(plan.Cues.Count);
        foreach(var cue in plan.Cues)
        {
            int n=cue.Ink.Samples.Count;
            if(n==0) throw new InvalidDataException("Cannot replay empty ink.");
            var replay=cue.Ink.Replay;
            OneNoteInspiredMetadata.ValidateReplay(replay);
            bool interpolate=replay is not null && n>1 && cue.OffsetMilliseconds>0;
            long start=interpolate
                ? Math.Max(0, cue.OffsetMilliseconds-(long)replay!.DurationMilliseconds)
                : cue.OffsetMilliseconds;
            segments.Add(new Segment(cue,start,n,interpolate));
        }
        return new AudioInkProgressPlan(plan,segments.AsReadOnly());
    }
    public AudioInkProgressFrame FrameAt(long positionMilliseconds)
    {
        long now=Math.Clamp(positionMilliseconds,0,_plan.DurationMilliseconds);
        int completed=_plan.LatestIndex(now);
        Guid pageId=Guid.Empty;
        long latestStart=-1;
        int latestOrdinal=-1;
        // Choose the page of the most recently STARTED visible stroke. This
        // lets page transitions preview an in-progress stroke before it ends.
        for(int i=0;i<_segments.Count;i++)
        {
            var seg=_segments[i];
            if(now>=seg.Start && (seg.Start>latestStart ||
                (seg.Start==latestStart && i>latestOrdinal)))
            {
                latestStart=seg.Start; latestOrdinal=i; pageId=seg.Cue.PageId;
            }
        }
        if(pageId==Guid.Empty && _segments.Count>0) pageId=_segments[0].Cue.PageId;
        var items=new List<AudioInkProgressItem>();
        foreach(var seg in _segments)
        {
            if(seg.Cue.PageId!=pageId || now<seg.Start) continue;
            if(now<seg.Cue.OffsetMilliseconds && !seg.Interpolate) continue;
            int visible=seg.Samples;
            bool estimated=false;
            if(seg.Interpolate && now<seg.Cue.OffsetMilliseconds)
            {
                long elapsed=now-seg.Start;
                long span=seg.Cue.OffsetMilliseconds-seg.Start;
                // Deterministic integer arithmetic; never divide by zero.
                visible=(int)Math.Clamp((elapsed*seg.Samples+span-1)/span,1,seg.Samples);
                estimated=true;
            }
            items.Add(new AudioInkProgressItem(seg.Cue,visible,seg.Samples,estimated));
        }
        return new AudioInkProgressFrame(pageId,now,completed,items.AsReadOnly());
    }
}
