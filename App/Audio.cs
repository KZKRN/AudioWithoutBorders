using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Threading.Channels;
using System.Buffers;

namespace AWB;

internal record Endpoint(string Id,string Label)
{
    public override string ToString()=>Label;
}

internal sealed class Audio
{
    public volatile string Selected="",Info="",Fault="";
    public volatile float Peak;
    public static IEnumerable<Endpoint> List()
    {
        yield return new("","跟随 Windows 默认播放设备");
        using var devices=new MMDeviceEnumerator();
        foreach(var device in devices.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
            using(device) yield return new(device.ID,device.FriendlyName);
    }

    MMDevice Open(MMDeviceEnumerator devices)
    {
        var id=Selected;
        return id==""?devices.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia):devices.GetDevice(id);
    }

    async Task Watch(string id,Func<bool> running,CancellationToken stop)
    {
        Fault="";
        while(running())
        {
            await Task.Delay(750,stop);
            using var devices=new MMDeviceEnumerator();
            using var current=Open(devices);
            if(current.ID!=id || current.State!=DeviceState.Active) return;
        }
        throw new IOException("设备停止工作");
    }

    public async Task Run(Room room,Sender? sender,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var devices=new MMDeviceEnumerator();
                using var device=Open(devices);
                if(sender==null)
                {
                    using var player=new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync()
                        .WithMmcssThreadPriority("Audio").WithLatency(20).WithLowLatency(false).Build();
                    player.Init(room.Mix);
                    player.Play();
                    Info=$"{device.FriendlyName}  ·  {(player.LowLatencyActive?"IAudioClient3":"共享模式")} {player.LatencyMilliseconds:F1} ms";
                    await Watch(device.ID,()=>player.PlaybackState==PlaybackState.Playing,stop);
                }
                else await Capture(device,room,sender,stop);
            }
            catch(Exception error) when(!stop.IsCancellationRequested)
            {
                Fault=error.Message+" · 正在恢复";
                await Task.Delay(1200,stop);
            }
        }
    }

    async Task Capture(MMDevice device,Room room,Sender sender,CancellationToken stop)
    {
        var queue=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8){FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true},
            block=>ArrayPool<byte>.Shared.Return(block));
        using var recorder=new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithLoopbackCapture()
            .WithEventSync().WithFormat(new WaveFormat(48000,16,2)).WithBufferLength(20).WithMmcssThreadPriority("Audio").Build();
        byte[] pending=new byte[960];
        int filled=0;
        recorder.DataAvailable+=(data,flags,_,_)=>{
            while(!data.IsEmpty)
            {
                int size=Math.Min(960-filled,data.Length);
                if(((int)flags&2)!=0) pending.AsSpan(filled,size).Clear();
                else data[..size].CopyTo(pending.AsSpan(filled));
                filled+=size;
                data=data[size..];
                if(filled!=960) continue;
                var block=ArrayPool<byte>.Shared.Rent(960);
                pending.CopyTo(block,0);
                if(!queue.Writer.TryWrite(block)) ArrayPool<byte>.Shared.Return(block);
                filled=0;
            }
        };
        recorder.StartRecording();
        Info=device.FriendlyName+"  ·  WASAPI Loopback";
        async Task Pump()
        {
            await foreach(var block in queue.Reader.ReadAllAsync(stop))
            {
                try
                {
                    float peak=0;
                    for(int index=0;index<960;index+=2) peak=Math.Max(peak,Math.Abs(BitConverter.ToInt16(block,index)/32768f));
                    Peak=Math.Max(peak,Peak*.96f);
                    sender.Send(block.AsSpan(0,960));
                    Interlocked.Increment(ref room.Sent);
                }
                finally{ArrayPool<byte>.Shared.Return(block);}
            }
        }
        var sending=Pump();
        try {await Watch(device.ID,()=>!sending.IsCompleted && recorder.CaptureState!=CaptureState.Stopped,stop);}
        finally {queue.Writer.TryComplete();await sending;}
    }
}
