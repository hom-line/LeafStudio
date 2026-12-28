namespace TestNotes.DocumentCore;

/// <summary>ON-I2-C1: deterministic, read-only alignment of independently recorded WAV
/// completion-time anchors and currently present, visible ink. This is not sample-accurate
/// ink recreation; an ink stroke becomes visible at its committed timestamp.</summary>
public sealed record AudioInkPlaybackCue(Guid PageId, Guid StrokeId, long OffsetMilliseconds,
    int PageIndex, InkElement Ink);

public sealed class AudioInkPlaybackPlan
{
    private readonly IReadOnlyList<AudioInkPlaybackCue> _cues;
    public Guid DocumentId { get; }
    public Guid RecordingId { get; }
    public long DurationMilliseconds { get; }
    public IReadOnlyList<AudioInkPlaybackCue> Cues => _cues;
    public int MissingAnchorCount { get; }
    public int TotalAnchorCount => _cues.Count + MissingAnchorCount;
    private AudioInkPlaybackPlan(Guid documentId, Guid recordingId, long duration,
        IReadOnlyList<AudioInkPlaybackCue> cues, int missing)
    {
        DocumentId=documentId; RecordingId=recordingId; DurationMilliseconds=duration;
        _cues=cues; MissingAnchorCount=missing;
    }
    public static AudioInkPlaybackPlan Create(AudioTimelineRecording session, NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(document);
        AudioTimelineSidecarStore.Validate(session);
        if (document.Id == Guid.Empty || document.Id != session.DocumentId)
            throw new InvalidDataException("Audio/document identity mismatch; playback refused.");
        var located=new Dictionary<Guid,(Guid Page,int PageIndex,InkElement Ink)>();
        var strokeIds=new HashSet<Guid>();
        var pageIds=new HashSet<Guid>();
        for (int i=0;i<document.Pages.Count;i++)
        {
            var page=document.Pages[i];
            if (page.Id==Guid.Empty || !pageIds.Add(page.Id))
                throw new InvalidDataException("Invalid or duplicated note page ID.");
            foreach (var layer in page.Layers)
            foreach (var ink in layer.Elements.OfType<InkElement>())
            {
                if (ink.Id==Guid.Empty || !strokeIds.Add(ink.Id))
                    throw new InvalidDataException("Invalid or duplicated note ink ID.");
                // Hidden layers / deleted strokes are not silently presented as synchronized ink.
                if(layer.IsVisible && ink.Samples.Count>0) located.Add(ink.Id,(page.Id,i,ink));
            }
        }
        var cues=new List<AudioInkPlaybackCue>();
        int missing=0;
        foreach (var anchor in session.InkAnchors)
        {
            if(located.TryGetValue(anchor.StrokeId,out var ink) && ink.Page==anchor.PageId)
                cues.Add(new AudioInkPlaybackCue(anchor.PageId,anchor.StrokeId,
                    anchor.OffsetMilliseconds,ink.PageIndex,ink.Ink));
            else missing++;
        }
        return new AudioInkPlaybackPlan(session.DocumentId,session.RecordingId,
            session.DurationMilliseconds,cues.AsReadOnly(),missing);
    }
    /// <summary>Index of latest completed matching stroke; -1 means no ink should appear yet.</summary>
    public int LatestIndex(long elapsedMilliseconds)
    {
        if (elapsedMilliseconds < 0) return -1;
        int lo=0, hi=_cues.Count;
        while(lo<hi)
        {
            int mid=lo+(hi-lo)/2;
            if(_cues[mid].OffsetMilliseconds<=elapsedMilliseconds) lo=mid+1;
            else hi=mid;
        }
        return lo-1;
    }
    public IReadOnlyList<AudioInkPlaybackCue> VisibleOnPage(Guid pageId,long elapsedMilliseconds)
    {
        int last=LatestIndex(elapsedMilliseconds);
        if(last<0) return Array.Empty<AudioInkPlaybackCue>();
        var result=new List<AudioInkPlaybackCue>();
        for(int i=0;i<=last;i++)
            if(_cues[i].PageId==pageId) result.Add(_cues[i]);
        return result;
    }
}
