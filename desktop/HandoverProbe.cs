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
        private readonly string output;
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
                    while(!stop.IsCancellationRequested)
                    {
                        Marshal.ThrowExceptionForHR(meter.GetPeakValue(out var peak));
                        var ms=clock.Elapsed.TotalMilliseconds;
                        peaks.Enqueue((ms,peak));
                        while(peaks.TryPeek(out var old)&&old.Ms<ms-8000)peaks.TryDequeue(out _);
                        Thread.Sleep(8);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(obj);Marshal.ReleaseComObject(device);Marshal.ReleaseComObject(enumerator);
                }
            }
            catch(Exception ex){Mark("meter error: "+ex.Message);}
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
                        peaks=peaks.Where(x=>x.Ms>=at-1500).Select(x=>new{ms=Math.Round(x.Ms-at,1),x.Peak})};
                    File.AppendAllText(output,JsonSerializer.Serialize(snapshot)+Environment.NewLine);
                }
                catch(OperationCanceledException){}
                catch(IOException){}
            });
        }
        public void Dispose(){stop.Cancel();}
    }}
