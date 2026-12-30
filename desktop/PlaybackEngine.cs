using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace LocalMusic.Desktop;

/// <summary>Windows-only decoder/transport adapter. Never chooses a track or shuffle order.</summary>
internal sealed class PlaybackEngine : IDisposable
{
    private readonly MediaPlayer player = new() { AutoPlay = false };
    private SystemMediaTransportControls? smtc;
    private MediaSource? mediaSource;
    private StorageItemThumbnail? systemThumbnail;
    private TaskCompletionSource<bool>? opening;
    private bool ready;
    public event Action? Ended;
    public event Action<string>? Failed;
    public event Action<SystemMediaTransportControlsButton>? SystemCommand;
    public string SystemControlsStatus { get; private set; } = "System media controls unavailable";
    internal int OpenCount{get;private set;}
    internal double AppliedVolume=>player.Volume;
    internal bool AppliedMuted=>player.IsMuted;
    public long Position => ready ? Math.Max(0,(long)player.PlaybackSession.Position.TotalMilliseconds) : 0;
    public long Duration => ready ? Math.Max(0,(long)player.PlaybackSession.NaturalDuration.TotalMilliseconds) : 0;
    public bool Playing => ready && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public PlaybackEngine()
    {
        player.MediaOpened += (_,_) => opening?.TrySetResult(true);
        player.MediaFailed += (_,args) =>
        {
            var open = opening;
            if (open is not null) open.TrySetException(new InvalidOperationException(args.ErrorMessage));
            else Failed?.Invoke("Windows could not play this audio: " + args.ErrorMessage);
        };
        player.MediaEnded += (_,_) => { if (ready) Ended?.Invoke(); };
        try
        {
            // Isolated diagnostics must not register a competing global media session.
            if(Environment.GetCommandLineArgs().Contains("--skip-smtc")){player.CommandManager.IsEnabled=false;player.SystemMediaTransportControls.IsEnabled=false;return;}
            // Route all system transport commands back through the shared policy controller.
            player.CommandManager.IsEnabled = false;
            smtc = player.SystemMediaTransportControls;
            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = smtc.IsPauseEnabled = smtc.IsNextEnabled = smtc.IsPreviousEnabled = true;
            smtc.ButtonPressed += (_,args) => SystemCommand?.Invoke(args.Button);
            smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            SystemControlsStatus = "System media controls connected";
        }
        catch (Exception e) { SystemControlsStatus = $"System media controls unavailable ({e.GetType().Name})"; }
    }

    public async Task OpenAsync(Track track,long position, bool play)
    {
        Pause();
        ready=false;
        var file=await StorageFile.GetFileFromPathAsync(track.Uri);
        var source=MediaSource.CreateFromStorageFile(file);
        var old=mediaSource;
        mediaSource=source;
        var signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        opening=signal;
        try
        {
            player.AutoPlay=false;
            player.Source=source;
            old?.Dispose();
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(15));
            ready=true;OpenCount++;
            Seek(position);
            if(play)Play();else Pause();
            await UpdateMetadata(track,file);
        }
        catch
        {
            player.Source=null;
            source.Dispose();mediaSource=null;ready=false;
            throw;
        }
        finally { opening=null; }
    }

    public void SetVolume(int level,bool muted){player.Volume=Math.Clamp(level,0,100)/100d;player.IsMuted=muted;}
    public void Play(){if(ready){player.Play();UpdateStatus(MediaPlaybackStatus.Playing);}}
    public void Pause(){player.Pause();if(ready)UpdateStatus(MediaPlaybackStatus.Paused);}
    public void Seek(long position)
    {
        if (!ready) return;
        var max=Duration;
        player.PlaybackSession.Position=TimeSpan.FromMilliseconds(Math.Clamp(position,0,max>0?max:long.MaxValue));
    }

    public void Clear()
    {
        Pause();ready=false;player.Source=null;mediaSource?.Dispose();mediaSource=null;systemThumbnail?.Dispose();systemThumbnail=null;
        if(smtc is not null)
        {
            try { smtc.DisplayUpdater.ClearAll();smtc.DisplayUpdater.Update();smtc.PlaybackStatus=MediaPlaybackStatus.Closed; } catch {}
        }
    }

    private void UpdateStatus(MediaPlaybackStatus status) { try { if(smtc is not null)smtc.PlaybackStatus=status; } catch {} }
    private async Task UpdateMetadata(Track track, StorageFile file)
    {
        if(smtc is null)return;
        try
        {
            var d=smtc.DisplayUpdater;
            d.ClearAll(); d.Type=MediaPlaybackType.Music;
            d.MusicProperties.Title=track.Title; d.MusicProperties.Artist=track.Artist;
            d.MusicProperties.AlbumTitle=track.Album;
            systemThumbnail?.Dispose();systemThumbnail=null;
            try
            {
                var image=await file.GetThumbnailAsync(ThumbnailMode.MusicView,256);
                if(image is not null&&image.Type==ThumbnailType.Image)
                {
                    systemThumbnail=image;
                    d.Thumbnail=RandomAccessStreamReference.CreateFromStream(image);
                }
                else image?.Dispose();
            }
            catch{}
            d.Update();
        }
        catch {}
    }
    public void ReportPlayback(bool playing) => UpdateStatus(playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused);
    public void UpdateSystemTimeline(long position,long length)
    {
        if(smtc is null || !ready)return;
        try
        {
            var duration=TimeSpan.FromMilliseconds(length);
            smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime=TimeSpan.Zero,MinSeekTime=TimeSpan.Zero,Position=TimeSpan.FromMilliseconds(position),
                MaxSeekTime=duration,EndTime=duration
            });
        }
        catch {}
    }

    public void Dispose()
    {
        Clear();player.Dispose();
    }
}