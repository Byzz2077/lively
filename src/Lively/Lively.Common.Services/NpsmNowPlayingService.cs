using Lively.Models.Services;
using NPSMLib;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

namespace Lively.Common.Services
{
    public class NpsmNowPlayingService : INowPlayingService
    {
        public event EventHandler<NowPlayingEventArgs> NowPlayingTrackChanged;
        public event EventHandler<NowPlayingTimelineEventArgs> NowPlayingTimelineChanged;

        private static readonly bool isWindows11_OrGreater = Environment.OSVersion.Version.Build >= 22000;
        private static readonly DateTime unixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        // Players don't always notify every change (or a notification is missed), so the timeline is also re-read now and then.
        private const int timelinePollMs = 2000;
        // A re-read only counts as a change if the live position disagrees by more than this (seconds).
        private const double timelineDriftTolerance = 0.25;
        private readonly NowPlayingSessionManager manager = new NowPlayingSessionManager();
        private static readonly object lockObject = new object();
        private MediaPlaybackDataSource src;
        private NowPlayingSession session;
        private NowPlayingEventArgs model;
        private NowPlayingTimelineEventArgs timeline;
        private Timer timelineTimer;

        public NpsmNowPlayingService() { }

        public NowPlayingEventArgs CurrentTrack => model;

        public NowPlayingTimelineEventArgs CurrentTimeline => timeline;

        public void Start()
        {
            manager.SessionListChanged += SessionListChanged;
            SessionListChanged(null, null);
            timelineTimer = new Timer(_ => UpdateTimeline(), null, timelinePollMs, timelinePollMs);
        }

        public void Stop()
        {
            manager.SessionListChanged -= SessionListChanged;
            timelineTimer?.Dispose();
            timelineTimer = null;
            if (src is not null)
                src.MediaPlaybackDataChanged -= MediaPlaybackDataChanged;
        }

        private void SessionListChanged(object sender, NowPlayingSessionManagerEventArgs e)
        {
            lock (lockObject)
            {
                session = manager.CurrentSession;
                SetupEvents();
            }
            UpdateMedia();
            UpdateTimeline();
        }

        private void SetupEvents()
        {
            // Stop listening to the previous session, otherwise its events keep arriving after a switch.
            if (src is not null)
                src.MediaPlaybackDataChanged -= MediaPlaybackDataChanged;
            src = null;

            if (session is not null)
            {
                src = session.ActivateMediaPlaybackDataSource();
                src.MediaPlaybackDataChanged += MediaPlaybackDataChanged;
            }
        }

        private void MediaPlaybackDataChanged(object sender, MediaPlaybackDataChangedArgs e)
        {
            if (e.DataChangedEvent != MediaPlaybackDataChangedEvent.TimelinePropertiesChanged)
                UpdateMedia();
            UpdateTimeline();
        }

        private void UpdateMedia()
        {
            if (session != null)
            {
                lock (lockObject)
                {
                    try
                    {
                        var media = src.GetMediaObjectInfo();
                        var mediaPlaybackInfo = src.GetMediaPlaybackInfo();
                        using var thumbnail = src.GetThumbnailStream();
                        var thumbnailString = thumbnail is null ? null : CreateThumbnail(thumbnail);

                        switch (mediaPlaybackInfo.PlaybackState)
                        {
                            case MediaPlaybackState.Playing:
                            case MediaPlaybackState.Changing:
                            case MediaPlaybackState.Opened:
                            case MediaPlaybackState.Paused:
                                {
                                    //ignore if title is missing
                                    if (string.IsNullOrEmpty(media.Title))
                                        break;

                                    //Media playback started.
                                    //Rough media changed check.
                                    //Thumbnail available (stream becomes available.)
                                    //Thumbnail updated (stream updated to latest art.)
                                    if (model is null
                                        || media.Title != model.Title || media.Artist != model.Artist
                                        || model.Thumbnail is null && thumbnailString != null
                                        || model.Thumbnail != null && thumbnailString != null && !thumbnailString.Equals(model.Thumbnail))
                                    {
                                        model = new NowPlayingEventArgs
                                        {
                                            AlbumArtist = media.AlbumArtist,
                                            AlbumTitle = media.AlbumTitle,
                                            AlbumTrackCount = (int)media.AlbumTrackCount,
                                            Artist = media.Artist,
                                            Genres = media.Genres?.ToList(),
                                            PlaybackType = MediaPlaybackDataSource.MediaSchemaToMediaPlaybackMode(media.MediaClassPrimaryID).ToString(),
                                            Subtitle = media.Subtitle,
                                            Thumbnail = thumbnailString,
                                            Title = media.Title,
                                            TrackNumber = (int)media.TrackNumber
                                        };
                                        NowPlayingTrackChanged?.Invoke(this, model);
                                    }
                                }
                                break;
                            case MediaPlaybackState.Closed:
                            case MediaPlaybackState.Stopped:
                            case MediaPlaybackState.Unknown:
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine(ex);
                    }
                }
            }
            else
            {
                lock (lockObject)
                {
                    model = null;
                    NowPlayingTrackChanged?.Invoke(this, model);
                }
            }
        }

        private void UpdateTimeline()
        {
            NowPlayingTimelineEventArgs changed = null;
            lock (lockObject)
            {
                try
                {
                    var now = ToUnixMs(DateTime.UtcNow);
                    NowPlayingTimelineEventArgs next;
                    if (session is null || src is null)
                    {
                        next = new NowPlayingTimelineEventArgs { PlaybackState = MediaPlaybackState.Closed.ToString(), PlaybackRate = 1, Timestamp = now, PositionSetTime = now };
                    }
                    else
                    {
                        var media = src.GetMediaObjectInfo();
                        var info = src.GetMediaPlaybackInfo();
                        var tl = src.GetMediaTimelineProperties();

                        // PositionSetFileTime is the moment Position was valid. Some players leave it empty (year 1601) or
                        // send nonsense; then the position is taken as "now".
                        long setAt;
                        try
                        {
                            setAt = ToUnixMs(tl.PositionSetFileTime.ToUniversalTime());
                        }
                        catch
                        {
                            setAt = 0;
                        }
                        if (setAt <= 0 || setAt > now + 5000)
                            setAt = now;

                        var start = tl.StartTime.TotalSeconds;
                        var duration = tl.EndTime.TotalSeconds - start;
                        var rate = info.PlaybackRate;
                        next = new NowPlayingTimelineEventArgs
                        {
                            Title = media.Title,
                            Artist = media.Artist,
                            PlaybackState = info.PlaybackState.ToString(),
                            PlaybackRate = rate > 0 && rate < 16 ? rate : 1,
                            Position = Math.Max(0, tl.Position.TotalSeconds - start),
                            PositionSetTime = setAt,
                            Duration = duration > 0 ? duration : 0,
                            Timestamp = now,
                        };
                    }

                    if (IsSameTimeline(timeline, next, now))
                        return;

                    timeline = changed = next;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                }
            }
            // Raised outside the lock: handlers marshal to the UI thread synchronously.
            if (changed is not null)
                NowPlayingTimelineChanged?.Invoke(this, changed);
        }

        private static bool IsSameTimeline(NowPlayingTimelineEventArgs a, NowPlayingTimelineEventArgs b, long now)
        {
            if (a is null || b is null)
                return false;
            if (a.PlaybackState != b.PlaybackState || a.Title != b.Title || a.Artist != b.Artist
                || Math.Abs(a.Duration - b.Duration) > 0.5 || Math.Abs(a.PlaybackRate - b.PlaybackRate) > 0.001)
                return false;
            return Math.Abs(LivePosition(a, now) - LivePosition(b, now)) <= timelineDriftTolerance;
        }

        private static double LivePosition(NowPlayingTimelineEventArgs t, long now) =>
            t.PlaybackState == nameof(MediaPlaybackState.Playing) ? t.Position + (now - t.PositionSetTime) / 1000.0 * t.PlaybackRate : t.Position;

        private static long ToUnixMs(DateTime utc) => (long)(utc - unixEpoch).TotalMilliseconds;

        private static string CreateThumbnail(Stream stream)
        {
            using var ms = new MemoryStream();
            ms.Seek(0, SeekOrigin.Begin);
            stream.CopyTo(ms);
            if (!isWindows11_OrGreater)
            {
                //In Win10 there is transparent borders for some apps
                using var bmp = new Bitmap(ms);
                if (IsPixelAlpha(bmp, 0, 0))
                    return CropImage(bmp, 34, 1, 233, 233);
            }
            var array = ms.ToArray();
            return Convert.ToBase64String(array);
        }

        private static string CropImage(Bitmap bmp, int x, int y, int width, int height)
        {
            var rect = new Rectangle(x, y, width, height);

            using var croppedBitmap = new Bitmap(rect.Width, rect.Height, bmp.PixelFormat);

            var gfx = Graphics.FromImage(croppedBitmap);
            gfx.DrawImage(bmp, 0, 0, rect, GraphicsUnit.Pixel);

            using var ms = new MemoryStream();
            croppedBitmap.Save(ms, ImageFormat.Png);
            byte[] byteImage = ms.ToArray();
            return Convert.ToBase64String(byteImage);
        }

        private static bool IsPixelAlpha(Bitmap bmp, int x, int y) => bmp.GetPixel(x, y).A == 0;
    }
}
