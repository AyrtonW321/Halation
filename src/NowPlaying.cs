using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

class Track
{
    public string Title, Artist;
    public Image Cover; // may be null
    public Color[] Colors; // strongest first
}

// Watches Spotify through Windows' media controls. Sleeps until Windows reports a change.
class NowPlaying
{
    // Raised on a background thread, with null when Spotify is not playing.
    public event Action<Track> Changed;

    readonly object gate = new object();
    readonly System.Threading.Timer refresh;
    readonly List<Session> sessions = new List<Session>();
    Manager manager;
    volatile bool rewatch = true;

    public NowPlaying()
    {
        refresh = new System.Threading.Timer(_ => Refresh());
        Soon(0);
    }

    // Spotify sends several events per song, so wait for them to settle.
    void Soon(int delay = 250) { refresh.Change(delay, Timeout.Infinite); }

    void Refresh()
    {
        lock (gate)
            try
            {
                if (manager == null)
                {
                    manager = Wait(Manager.RequestAsync());
                    manager.SessionsChanged += (s, e) => { rewatch = true; Soon(); };
                }
                if (rewatch) { rewatch = false; Watch(); }
                Session playing = sessions.Find(s => s.GetPlaybackInfo().PlaybackStatus == Status.Playing);
                if (playing == null) { Raise(null); return; }

                var info = Wait(playing.TryGetMediaPropertiesAsync());
                Image cover = Cover(info.Thumbnail);
                Raise(new Track
                {
                    Title = info.Title,
                    Artist = info.Artist,
                    Cover = cover,
                    Colors = cover == null ? Palette.Neutral : Palette.FromCover(cover)
                });
            }
            catch (Exception) { rewatch = true; Soon(2000); } // Spotify closed or was not ready; ask again
    }

    void Watch()
    {
        var old = sessions.ToArray();
        sessions.Clear();
        foreach (var s in manager.GetSessions().Where(s => s.SourceAppUserModelId.IndexOf("Spotify", StringComparison.OrdinalIgnoreCase) >= 0))
        {
            s.PlaybackInfoChanged += OnPlayback;
            s.MediaPropertiesChanged += OnMedia;
            sessions.Add(s);
        }
        foreach (var s in old)
            try
            {
                s.PlaybackInfoChanged -= OnPlayback;
                s.MediaPropertiesChanged -= OnMedia;
            }
            catch (Exception) { } // that session has already closed
    }

    void OnPlayback(Session s, PlaybackInfoChangedEventArgs e) { Soon(); }
    void OnMedia(Session s, MediaPropertiesChangedEventArgs e) { Soon(); }

    void Raise(Track track)
    {
        var handler = Changed;
        if (handler != null) handler(track);
    }

    // The cover is shrunk to dashboard size; a missing or unreadable one should not cost the glow.
    static Image Cover(IRandomAccessStreamReference source)
    {
        if (source == null) return null;
        try
        {
            using (var stream = Wait(source.OpenReadAsync()))
            using (var reader = new DataReader(stream))
            {
                var bytes = new byte[Wait(reader.LoadAsync((uint)stream.Size))];
                reader.ReadBytes(bytes);
                using (var image = Image.FromStream(new MemoryStream(bytes))) return new Bitmap(image, 192, 192);
            }
        }
        catch (Exception) { return null; }
    }

    // The in-box compiler cannot await these, and this only runs on a background thread.
    static T Wait<T>(IAsyncOperation<T> operation)
    {
        for (int i = 0; operation.Status == AsyncStatus.Started; i++)
        {
            if (i == 500) throw new TimeoutException();
            Thread.Sleep(10);
        }
        return operation.GetResults();
    }
}
