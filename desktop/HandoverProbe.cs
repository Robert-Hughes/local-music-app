using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;

namespace LocalMusic.Desktop;

// Diagnostic peak readback only: never changes the endpoint or system mixer.
internal static class HandoverProbe
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator {}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow,int mask,out IntPtr collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid,int clsctx,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)] out object result);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPeakMeter { [PreserveSig] int GetPeakValue(out float value); }

    internal static bool TraceEnabled=>Environment.GetEnvironmentVariable("LOCAL_MUSIC_HANDOVER_TRACE")=="1";
    private static readonly ConcurrentDictionary<uint,byte> webPids=new();
    internal static void TrackWebView(uint pid)=>webPids.TryAdd(pid,0);
    [ComImport,Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid,uint flags,out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid,uint flags,out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator enumerator);
    }
    [ComImport,Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index,[MarshalAs(UnmanagedType.IUnknown)]out object session);
    }
    [ComImport,Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name,IntPtr ctx);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path,IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group,IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }
    [ComImport,Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionVolume
    {
        [PreserveSig] int SetMasterVolume(float v,IntPtr ctx);
        [PreserveSig] int GetMasterVolume(out float v);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)]bool muted,IntPtr ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)]out bool muted);
    }

    public static Task<(double Ms,float Peak)[]> Measure(int milliseconds,TaskCompletionSource<bool>? ready=null)
        =>Task.Run(()=>
        {
            var enumerator=(IDeviceEnumerator)(object)new DeviceEnumerator();
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0,1,out var device));
            var guid=typeof(IPeakMeter).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref guid,23,IntPtr.Zero,out var obj));
            try
            {
                var meter=(IPeakMeter)obj;
                var timer=Stopwatch.StartNew();
                var samples=new List<(double,float)>();
                ready?.TrySetResult(true);
                while(timer.ElapsedMilliseconds<milliseconds)
                {
                    Marshal.ThrowExceptionForHR(meter.GetPeakValue(out var peak));
                    samples.Add((timer.Elapsed.TotalMilliseconds,peak));
                    Thread.Sleep(8);
                }
                return samples.ToArray();
            }
            finally
            {
                Marshal.ReleaseComObject(obj);Marshal.ReleaseComObject(device);Marshal.ReleaseComObject(enumerator);
            }
        });
    internal sealed class Trace : IDisposable
    {
        private readonly Stopwatch clock=Stopwatch.StartNew();
        private readonly CancellationTokenSource stop=new();
        private readonly ConcurrentQueue<(double Ms,float Peak)> peaks=new();
        private readonly ConcurrentQueue<(double Ms,string Text)> events=new();
        private readonly ConcurrentQueue<(double Ms,string Source,uint Pid,float Peak,float Volume,bool Muted,int State)> sessions=new();
        private readonly string output;
        private readonly object outputLock=new();
        private readonly Task worker;
        public Trace(string directory)
        {
            output=Path.Combine(directory,"handover-trace.jsonl");
            worker=Task.Run(Sample);
        }
        private void Sample()
        {
            try
            {
                var enumerator=(IDeviceEnumerator)(object)new DeviceEnumerator();
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0,1,out var device));
                var guid=typeof(IPeakMeter).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref guid,23,IntPtr.Zero,out var obj));
                try
                {
                    var meter=(IPeakMeter)obj;
                    var sessionGuid=typeof(ISessionManager).GUID;
                    Marshal.ThrowExceptionForHR(device.Activate(ref sessionGuid,23,IntPtr.Zero,out var sessionObj));
                    var manager=(ISessionManager)sessionObj;
                    try
                    {
                        double nextSession=0;
                        while(!stop.IsCancellationRequested)
                        {
                            Marshal.ThrowExceptionForHR(meter.GetPeakValue(out var peak));
                            var ms=clock.Elapsed.TotalMilliseconds;
                            peaks.Enqueue((ms,peak));
                            if(ms>=nextSession){SampleSessions(manager,ms);nextSession=ms+22;}
                            while(peaks.TryPeek(out var old)&&old.Ms<ms-8000)peaks.TryDequeue(out _);
                            Thread.Sleep(8);
                        }
                    }
                    finally{Marshal.ReleaseComObject(sessionObj);}
                }
                finally
                {
                    Marshal.ReleaseComObject(obj);Marshal.ReleaseComObject(device);Marshal.ReleaseComObject(enumerator);
                }
            }
            catch(Exception ex){Mark("meter error: "+ex.Message);}
        }
        private void SampleSessions(ISessionManager manager,double ms)
        {
            if(manager.GetSessionEnumerator(out var list)<0)return;
            try
            {
                if(list.GetCount(out int count)<0)return;
                for(int i=0;i<count;i++)
                {
                    if(list.GetSession(i,out var o)<0)continue;
                    try
                    {
                        var control=(ISessionControl)o;
                        if(control.GetProcessId(out uint pid)<0)continue;
                        var source=pid==(uint)Environment.ProcessId?"local":webPids.ContainsKey(pid)?"webview":null;
                        if(source==null)continue;
                        if(o is not IPeakMeter meter||o is not ISessionVolume gain)continue;
                        control.GetState(out int state);
                        meter.GetPeakValue(out float peak);
                        gain.GetMasterVolume(out float volume);
                        gain.GetMute(out bool muted);
                        sessions.Enqueue((ms,source,pid,peak,volume,muted,state));
                    }
                    catch(InvalidCastException){}
                    finally{Marshal.ReleaseComObject(o);}
                }
                while(sessions.TryPeek(out var old)&&old.Ms<ms-8000)sessions.TryDequeue(out _);
            }
            finally{Marshal.ReleaseComObject(list);}
        }
        public void Mark(string message)
        {
            var ms=clock.Elapsed.TotalMilliseconds;
            events.Enqueue((ms,message));
            while(events.TryPeek(out var old)&&old.Ms<ms-8000)events.TryDequeue(out _);
        }
        public void Capture()
        {
            var at=clock.Elapsed.TotalMilliseconds;
            _=Task.Run(async()=>
            {
                try
                {
                    await Task.Delay(1400,stop.Token);
                    var snapshot=new{utc=DateTime.UtcNow,
                        events=events.Where(x=>x.Ms>=at-4000).Select(x=>new{ms=Math.Round(x.Ms-at,1),x.Text}),
                        peaks=peaks.Where(x=>x.Ms>=at-1500).Select(x=>new{ms=Math.Round(x.Ms-at,1),x.Peak}),
                        sessions=sessions.Where(x=>x.Ms>=at-1500).Select(x=>new{ms=Math.Round(x.Ms-at,1),x.Source,x.Pid,x.Peak,x.Volume,x.Muted,x.State})};
                    lock(outputLock)File.AppendAllText(output,JsonSerializer.Serialize(snapshot)+Environment.NewLine);
                }
                catch(OperationCanceledException){}
                catch(IOException){}
            });
        }
        public void Dispose(){stop.Cancel();}
    }
}
