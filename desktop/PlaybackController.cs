using Microsoft.UI.Dispatching;
using Windows.Media;
using System.Security.Cryptography;
using System.Text.Json;

namespace LocalMusic.Desktop;

/// <summary>UI-thread adapter; shared Rust core determines queue order, traversal, undo and restoration.</summary>
internal sealed class PlaybackController : IDisposable
{
    private readonly PlaybackEngine engine;
    private readonly AppState state;
    private readonly HandoverProbe.Trace? handoverTrace;
    private IVideoSource? video;
    private bool localAudioNeedsReopen;
    public string Preference {get;private set;}="";
    public VideoLink? ActiveLink {get;private set;}
    private Queue<VideoLink> remaining=new();
    public Func<string,IVideoSource?>? CreateVideo { get; set; }
    public bool VideoMode { get; private set; }
    public bool ShowingVideo => video != null;
    public string? VideoQuality=>video?.Quality;
    private readonly DispatcherQueue dispatcher;
    private readonly SemaphoreSlim serial=new(1,1);
    private JsonElement? undo;
    private bool checkpointable;
    private bool disposed;
    private string? root;
    private Track[] library=[];
    private Track[] queue=[];
    private int[] order=[];
    private int index=-1;
    private long restoredPosition;
    private bool desiredPlay;
    private string? title;
    private bool shuffled;
    private int repeat;
    private bool opening;
    private DateTime nextSave=DateTime.UtcNow;

    public event Action? Changed;
    public event Action<string>? Error;
    public Track[] Queue=>queue;
    public int[] Order=>order;
    public int Index=>index;
    public Track? Current=>index>=0&&index<queue.Length?queue[index]:null;
    public bool IsPlaying=>video?.Playing??engine.Playing;
    // Display the action the user can take, not the decoder's transient state during a track change.
    public bool WantsPlayback=>index>=0&&desiredPlay;
    public long Position=>opening?restoredPosition:video?.Position??engine.Position;
    private long LocalDuration=>opening?Current?.DurationMs??0:engine.Duration>0?engine.Duration:Current?.DurationMs??0;
    public long VideoDuration=>video?.Duration??0;
    internal int LocalOpenCount=>engine.OpenCount;
    internal double AppliedLocalVolume=>engine.AppliedVolume;
    internal bool AppliedLocalMuted=>engine.AppliedMuted;
    // The WebView initially has no duration. Retain the local timeline until
    // YouTube supplies a real duration instead of collapsing the slider to 1ms.
    public long Duration=>VideoDuration>0?VideoDuration:Math.Max(LocalDuration,video?.Position??0);
    private sealed record VolumeSettings(int Level,bool Muted);
    public int Volume {get;private set;}=100;
    public bool Muted {get;private set;}
    public bool Shuffled=>shuffled;
    public int RepeatMode=>repeat;
    public string Title=>title??"Queue";
    public string SystemControlsStatus=>engine.SystemControlsStatus;
    public bool Busy=>opening;

    public PlaybackController(AppState state,DispatcherQueue dispatcher)
    {
        Preference=state.Read<string>("video-kind.json")??"";
        this.state=state;this.dispatcher=dispatcher;engine=new();
        if(Environment.GetEnvironmentVariable("LOCAL_MUSIC_HANDOVER_TRACE")=="1")handoverTrace=new(state.DirectoryPath);
        var volume=state.Read<VolumeSettings>("volume.json");
        if(volume is not null){Volume=Math.Clamp(volume.Level,0,100);Muted=volume.Muted;}
        engine.SetVolume(Volume,Muted);
        engine.Ended+=()=>dispatcher.TryEnqueue(async()=>{if(video is null)await Next(false);});
        engine.Failed+=message=>dispatcher.TryEnqueue(()=>{if(disposed)return;desiredPlay=false;Error?.Invoke(message);Changed?.Invoke();});
        engine.SystemCommand+=button=>dispatcher.TryEnqueue(async()=>await HandleSystem(button));
    }

    private async Task HandleSystem(SystemMediaTransportControlsButton button)
    {
        switch(button)
        {
            case SystemMediaTransportControlsButton.Play:await SetPlaying(true);break;
            case SystemMediaTransportControlsButton.Pause:await SetPlaying(false);break;
            case SystemMediaTransportControlsButton.Next:await Next(true);break;
            case SystemMediaTransportControlsButton.Previous:await Previous();break;
        }
    }

    public Task SetLibrary(string libraryRoot,Snapshot snapshot,bool changeRoot=false)=>Run(async()=>
    {
        if(changeRoot&&root is not null&&root!=libraryRoot)
        {
            Save();CloseVideo();engine.Clear();queue=[];order=[];index=-1;title=null;undo=null;
            shuffled=false;repeat=0;desiredPlay=false;checkpointable=false;localAudioNeedsReopen=false;
        }
        // The initial cached snapshot may restore a queue before the fresh scan
        // completes. Rebind changed metadata by stable path without touching
        // queue order, navigation state, source, or playback position.
        if(root==libraryRoot&&queue.Length>0)
        {
            var byPath=snapshot.Tracks.ToDictionary(t=>t.Path,StringComparer.Ordinal);
            var updated=(Track[])queue.Clone();
            bool changed=false;
            for(int i=0;i<updated.Length;i++)
                if(byPath.TryGetValue(updated[i].Path,out var fresh)&&!SameMetadata(updated[i],fresh))
                {
                    updated[i]=fresh;changed=true;
                }
            if(changed)queue=updated;
        }
        root=libraryRoot;library=snapshot.Tracks;
        Changed?.Invoke();await Task.CompletedTask;
    });

    private static bool SameMetadata(Track a,Track b)=>
        a.Uri==b.Uri&&a.DurationMs==b.DurationMs&&a.Tags.Count==b.Tags.Count&&
        a.Tags.All(pair=>b.Tags.TryGetValue(pair.Key,out var values)&&pair.Value.SequenceEqual(values));

    public Task Restore() => Run(async()=>
    {
        if(queue.Length!=0||root is null)return;
        var saved=state.Read<PlaybackCheckpoint>("playback.json");
        if(saved is null)return;
        // Exact shared validation, portable identity and missing-item policy.
        var plan=NativeCore.Call<RestorePlan?>("checkpoint_resolve",new{saved,tracks=library,root});
        if(plan is null||plan.Members.Length==0)return;
        queue=plan.Members.Select(i=>library[i]).ToArray();
        title=saved.Title;shuffled=saved.Shuffled;repeat=saved.RepeatMode;
        order=plan.ShuffleOrder??(shuffled?MakeShuffle(queue.Length,plan.Index):NaturalOrder());
        index=plan.Index;undo=null;checkpointable=false;
        await Load(plan.Index,plan.PositionMs,false);
    });

    public Task StartCollection(CollectionCard collection,bool shuffle,int? startMember=null,Snapshot? source=null)
    {
        // Snapshot indexes can change during a refresh. Capture the immutable tracks before queueing a command.
        var tracks=source?.Tracks??library;
        return StartTracks(collection.Members.Select(i=>tracks[i]).ToArray(),collection.Title,shuffle,startMember);
    }

    // Queue membership is an immutable selection, not a live playlist or query.
    public Task StartTracks(Track[] selected,string sourceTitle,bool shuffle,int? startMember=null)
    {
        return Run(async()=>
        {
        if(selected.Length==0||(startMember is int start&&(start<0||start>=selected.Length)))return;
        var selectedOrder=shuffle?MakeShuffle(selected.Length,startMember):Enumerable.Range(0,selected.Length).ToArray();
        queue=selected;
        title=sourceTitle;shuffled=shuffle;order=selectedOrder;
        index=startMember??order[0];undo=null;checkpointable=true;
        await Load(index,0,true);Save();
        });
    }

    public Task PlayQueueIndex(int next)=>Run(async()=>
    {
        if(next<0||next>=queue.Length)return;
        undo=null;checkpointable=true;
        await Load(next,0,true);Save();
    });

    public Task Next(bool manual=true)=>Run(async()=>
    {
        if(index<0)return;
        var next=NativeCore.Call<int?>("traverse",new{order,current=index,direction=1,repeatMode=repeat,manual});
        if(next is null)
        {
            if(!manual){undo=null;PlaySource(false);desiredPlay=false;checkpointable=true;Save();}
            Changed?.Invoke();return;
        }
        if(manual&&next.Value!=index)UndoEvent(new{action="next",from=index,to=next.Value,positionMs=Position});
        else if(!manual)UndoEvent(new{action="invalidate"});
        checkpointable=true;
        await Load(next.Value,0,manual?desiredPlay:true);Save();
    });

    public Task Previous(bool forcePrevious=false)=>Run(async()=>
    {
        if(index<0)return;
        var p=NativeCore.Call<PreviousPlan>("previous_navigation",new
        {
            order,current=index,repeatMode=repeat,positionMs=Position,maxRewindMs=3000,forcePrevious
        });
        var undoPosition=UndoEvent(new{action="previous",current=index,previous=p.Index,navigates=p.Navigates});
        checkpointable=true;
        if(p.Navigates)await Load(p.Index,undoPosition??p.PositionMs,desiredPlay);
        else SeekSource(p.PositionMs);
        Save();Changed?.Invoke();
    });

    private long? UndoEvent(object evt)
    {
        var result=NativeCore.Call<SkipUndoResult>("skip_undo",new{state=undo,@event=evt});
        undo=result.State;return result.PositionMs;
    }

    public Task SetPlaying(bool play)=>Run(async()=>
    {
        if(index<0)return;
        PlaySource(play);
        desiredPlay=play;checkpointable=true;Save();Changed?.Invoke();
        await Task.CompletedTask;
    });
    private void PlaySource(bool play)
    {
        if(video is null){if(play)engine.Play();else engine.Pause();}
        else { video.SetPlaying(play);engine.ReportPlayback(play); }
    }

    private void SeekSource(long ms)
    {
        if(video is null)engine.Seek(ms);
        else video.Seek(ms);
    }

    public Task SetVideoMode(bool enabled)=>Run(async()=>
    {
        if(VideoMode==enabled)return;
        VideoMode=enabled;
        if(enabled)TryVideo(Position);
        else await ResumeLocal();
        Changed?.Invoke();
    });

    public Task ChooseVideo(string kind,string? id=null)=>Run(async()=>
    {
        // An explicit choice carries its kind to subsequent tracks; the
        // exact video ID applies only to this track, never to another one.
        Preference=kind;
        state.Write("video-kind.json",kind);
        if(video is not null&&ActiveLink?.Id==id){Changed?.Invoke();return;}
        VideoMode=true;
        var ms=Position;
        if(Current!=null)
        {
            bool wasVideo=video!=null;
            CloseVideo();
            if(!TryVideo(ms,id)&&wasVideo)await ResumeLocalAt(ms);
        }
        Changed?.Invoke();
    });

    private void CloseVideo()
    {
        var previous=video;
        video=null;ActiveLink=null;
        previous?.Dispose();
    }

    private async Task ResumeLocal()
    {
        if(video is null)return;
        handoverTrace?.Mark($"return to local: requested={Volume}, muted={Muted}, actual={engine.AppliedVolume}, decoder muted={engine.AppliedMuted}");
        handoverTrace?.Capture();
        long ms=video.Position;
        CloseVideo();
        handoverTrace?.Mark("WebView disposed");
        await ResumeLocalAt(ms);
        engine.UpdateSystemTimeline(Position,Duration);
        handoverTrace?.Mark($"return complete: actual={engine.AppliedVolume}, decoder muted={engine.AppliedMuted}");
    }

    private async Task ResumeLocalAt(long ms)
    {
        if(localAudioNeedsReopen&&Current is {} track)
        {
            // WinRT's Volume property updates while paused, but a previously
            // active render pipeline can briefly emit the old gain after a
            // WebView handover. Recreate that source at the latest gain.
            opening=true;restoredPosition=ms;
            try
            {
                handoverTrace?.Mark("reopen local source at current gain");
                engine.Clear();
                engine.SetVolume(Volume,Muted);
                await engine.OpenAsync(track,ms,false);
                if(disposed)return;
                engine.SetVolume(Volume,Muted);
                localAudioNeedsReopen=false;
            }
            catch{desiredPlay=false;checkpointable=false;throw;}
            finally{opening=false;}
        }
        else engine.Seek(ms);
        handoverTrace?.Mark("local play begin");
        PlaySource(desiredPlay);
    }

    private bool TryVideo(long ms,string? id=null)
    {
        remaining=new(VideoLink.Prioritise(VideoLink.Read(Current),Preference,id));
        return StartNextLink(ms);
    }

    private bool StartNextLink(long ms)
    {
        if(!VideoMode || !remaining.TryDequeue(out var link) || CreateVideo?.Invoke(link.Id) is not {} source)return false;
        handoverTrace?.Mark($"enter video: requested={Volume}, local={engine.AppliedVolume}");
        ActiveLink=link;
        engine.Pause();
        video=source;
        source.Failed+=message=>dispatcher.TryEnqueue(async()=>await Run(async()=>
        {
            if(video==source)
            {
                if(remaining.Count>0)
                {
                    var saved=source.Position;
                    CloseVideo();
                    if(StartNextLink(saved)){Changed?.Invoke();return;}
                    await ResumeLocalAt(saved);
                }
                else await ResumeLocal();
                Error?.Invoke($"Video unavailable ({message}). Using local audio.");
                Changed?.Invoke();
            }
        }));
        source.Ended+=()=>dispatcher.TryEnqueue(async()=>{if(video==source)await Next(false);});
        source.PlaybackChanged+=playing=>
        {
            if(video!=source)return;
            desiredPlay=playing;
            engine.ReportPlayback(playing);
            Changed?.Invoke();
        };
        engine.ReportPlayback(desiredPlay);
        source.SetVolume(Volume,Muted);
        source.Start(ms,desiredPlay);
        return true;
    }

    public void SetVolume(int level,bool muted)
    {
        level=Math.Clamp(level,0,100);
        if(Volume==level&&Muted==muted)return;
        if(video is not null)localAudioNeedsReopen=true;
        Volume=level;Muted=muted;
        engine.SetVolume(level,muted);
        video?.SetVolume(level,muted);
        handoverTrace?.Mark($"volume: requested={level}, muted={muted}, video={ShowingVideo}, actual={engine.AppliedVolume}");
        try{state.Write("volume.json",new VolumeSettings(level,muted));}
        catch(Exception ex){Error?.Invoke("Could not save volume: "+ex.Message);}
    }

    public Task Toggle()=>SetPlaying(!desiredPlay);
    public Task Seek(long position)=>Run(async()=>
    {
        if(index>=0){SeekSource(position);checkpointable=true;Save();Changed?.Invoke();}
        await Task.CompletedTask;
    });
    public Task ToggleShuffle()=>Run(async()=>
    {
        var nextShuffled=!shuffled;
        var nextOrder=nextShuffled?MakeShuffle(queue.Length,index>=0?index:null):NaturalOrder();
        shuffled=nextShuffled;order=nextOrder;
        UndoEvent(new{action="invalidate"});checkpointable=true;Save();Changed?.Invoke();
        await Task.CompletedTask;
    });
    public Task ChangeRepeat()=>Run(async()=>
    {
        repeat=(repeat+1)%3;checkpointable=true;Save();Changed?.Invoke();await Task.CompletedTask;
    });

    private int[] NaturalOrder()=>Enumerable.Range(0,queue.Length).ToArray();
    private static int[] MakeShuffle(int count,int? startIndex)=>
        ShuffleWithSeed(count,BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)),startIndex);

    // ABI seed is signed i64, just like Kotlin Long. Reinterpret all random
    // bits without overflow rather than emitting an invalid JSON u64.
    internal static int[] ShuffleWithSeed(int count,ulong seedBits,int? startIndex)=>
        NativeCore.Call<int[]>("shuffle_order",new{count,seed=unchecked((long)seedBits),startIndex});

    private async Task Load(int next,long position,bool play)
    {
        if(next<0||next>=queue.Length)return;
        CloseVideo();
        index=next;opening=true;restoredPosition=position;desiredPlay=play;Changed?.Invoke();
        try
        {
            // Keep the local decoder paused and ready for immediate fallback.
            await engine.OpenAsync(queue[index],position,play&&!VideoMode);
            localAudioNeedsReopen=false;
            if(!disposed && VideoMode && !TryVideo(position) && play)engine.Play();
        }
        catch{desiredPlay=false;checkpointable=false;throw;}
        finally{opening=false;Changed?.Invoke();}
    }

    private async Task Run(Func<Task> operation)
    {
        await serial.WaitAsync();
        try {if(!disposed)await operation();}
        catch(Exception ex){Error?.Invoke(ex.Message);Changed?.Invoke();}
        finally{serial.Release();}
    }

    private Track[]? checkpointQueue,checkpointLibrary;
    private string[]? checkpointIds,checkpointStable;
    private void Save()
    {
        if(!checkpointable||index<0||queue.Length==0||opening||root is null)return;
        try
        {
            // The queue's portable IDs depend on immutable queue/library snapshots,
            // not the player position. Avoid serializing the entire library on each
            // periodic playback checkpoint.
            if(!ReferenceEquals(checkpointQueue,queue)||!ReferenceEquals(checkpointLibrary,library))
            {
                var ids=queue.Select(t=>t.Uri).ToArray();
                checkpointStable=NativeCore.Call<string[]?>("portable_queue",new{ids,tracks=library});
                checkpointIds=ids;checkpointQueue=queue;checkpointLibrary=library;
            }
            state.Write("playback.json",new PlaybackCheckpoint(checkpointIds!,index,Position,title,shuffled,repeat,order,checkpointStable,root));
            nextSave=DateTime.UtcNow.AddSeconds(10);
        }
        catch(Exception e){Error?.Invoke("Could not save playback: "+e.Message);}
    }

    public void Tick()
    {
        if(DateTime.UtcNow>=nextSave){if(desiredPlay)Save();nextSave=DateTime.UtcNow.AddSeconds(10);engine.UpdateSystemTimeline(Position,Duration);}
    }

    public void Dispose()
    {
        if(disposed)return;
        Save();disposed=true;CloseVideo();engine.Dispose();handoverTrace?.Dispose();
    }
}
