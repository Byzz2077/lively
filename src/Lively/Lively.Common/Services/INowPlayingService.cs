using Lively.Models.Services;
using System;

namespace Lively.Common.Services
{
    public interface INowPlayingService
    {
        event EventHandler<NowPlayingEventArgs> NowPlayingTrackChanged;
        /// <summary>Raised when playback state, position (seek) or duration changes.</summary>
        event EventHandler<NowPlayingTimelineEventArgs> NowPlayingTimelineChanged;
        NowPlayingEventArgs CurrentTrack { get; }
        NowPlayingTimelineEventArgs CurrentTimeline { get; }
        void Start();
        void Stop();
    }
}
