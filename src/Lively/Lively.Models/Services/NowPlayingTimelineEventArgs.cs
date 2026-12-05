using System;

namespace Lively.Models.Services
{
    /// <summary>
    /// Playback timeline of the current media session, sent to web wallpapers as livelyPlaybackTimeline(json).
    /// The position is a snapshot: while playing, the live position is
    /// Position + (Date.now() - PositionSetTime) / 1000 * PlaybackRate.
    /// </summary>
    public class NowPlayingTimelineEventArgs : EventArgs
    {
        /// <summary>Title of the track this timeline belongs to (to match it with livelyCurrentTrack).</summary>
        public string Title { get; set; }
        /// <summary>Artist of the track this timeline belongs to.</summary>
        public string Artist { get; set; }
        /// <summary>Playing, Paused, Stopped, Changing, Opened, Closed or Unknown.</summary>
        public string PlaybackState { get; set; }
        /// <summary>Playback rate (1 = normal speed).</summary>
        public double PlaybackRate { get; set; }
        /// <summary>Position in seconds at the moment given by PositionSetTime.</summary>
        public double Position { get; set; }
        /// <summary>Unix time in milliseconds the Position refers to. Equals Timestamp when the player does not report it.</summary>
        public long PositionSetTime { get; set; }
        /// <summary>Track length in seconds, 0 when unknown.</summary>
        public double Duration { get; set; }
        /// <summary>Unix time in milliseconds when Lively read these values.</summary>
        public long Timestamp { get; set; }
    }
}
