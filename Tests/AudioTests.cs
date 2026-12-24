using AWB;
using Xunit;
using Xunit.Abstractions;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Net;

public class AudioTests(ITestOutputHelper output)
{
    static byte[] Block(short sample)=>MemoryMarshal.AsBytes(Enumerable.Repeat(sample,480).ToArray().AsSpan()).ToArray();
    [Fact]
    public void IndependentMix()
    {
        using var life=new CancellationTokenSource();
        Track first=new("one",new(),3,life), second=new("two",new(),3,life);
        for(int index=1;index<=8;index++)
        {
            first.Push(index,Block(24576));
            second.Push(index,Block(16384));
        }
        Mixer mixer=new(){Inputs=[first,second]};
        float Read()
        {
            byte[] data=new byte[1920];
            mixer.Read(data);
            return BitConverter.ToSingle(data);
        }
        first.Gain.Volume=second.Gain.Volume=1;
        Assert.Equal(1,Read());
        first.Gain.Muted=true;
        Assert.Equal(.5f,Read());
        second.Gain.Volume=.5f;
        Assert.Equal(.25f,Read());
        first.Gain.Volume=.5f;
        first.Gain.Muted=false;
        Assert.Equal(.625f,Read());
        Assert.Equal(first.Played,second.Played);
    }

    [Fact]
    public void SequenceAndBounds()
    {
        using var life=new CancellationTokenSource();
        Track input=new("test",new(),2,life);
        foreach(var index in new[]{2,1,2,4,5})input.Push(index,Block(1000));
        Assert.Equal(4,input.Received);
        input.Add(new float[1920]);
        Assert.Equal(1,input.Missing);
        var block=Block(1234);
        for(int index=6;index<50000;index++)input.Push(index,block);
        Assert.InRange(input.Depth,1,32);
        Assert.True(input.Overflows>0);
    }

    static async Task Until(Func<bool> condition,Func<string> diagnostic,int timeout=7000)
    {
        var watch=Stopwatch.StartNew();
        while(!condition())
        {
            Assert.True(watch.ElapsedMilliseconds<timeout,diagnostic());
            await Task.Delay(20);
        }
    }
    [Fact]
    public async Task TwoStreams()
    {
        using var cert=Pair.Create();
        var code=Pair.Code(cert);
        using var life=new CancellationTokenSource(30000);
        Room host=new(),first=new(){Address="127.0.0.1"},second=new(){Address="127.0.0.1"};
        var server=host.Host(cert,code,life.Token,true);
        async Task Produce(Sender sender,CancellationToken stop)
        {
            var block=Block(8192);
            while(!stop.IsCancellationRequested){sender.Send(block);await Task.Delay(5,stop);}
        }
        var one=first.Join(code,"A",Produce,life.Token);
        var two=second.Join(code,"B",Produce,life.Token);
        string Info()=>string.Join(",",host.Mix.Inputs.Select(t=>t.Name+"="+t.Received))+" "+host.Network+" "+first.Status+" "+first.Network+" "+second.Network+" "+server.Exception+" "+one.Exception;
        await Until(()=>host.Mix.Inputs.Length==2 && host.Mix.Inputs.All(track=>track.Received>=6),Info);
        var original=host.Mix.Inputs.First(track=>track.Name=="A");
        var data=new byte[1920];
        host.Mix.Read(data);
        Assert.Equal(.4f,BitConverter.ToSingle(data),4);
        original.Gain.Muted=true;
        long before=original.Received;
        await Until(()=>original.Received>before,Info);
        host.Mix.Read(data);
        Assert.Equal(.2f,BitConverter.ToSingle(data),4);
        var time=Stopwatch.StartNew();
        original.Cut();
        await Until(()=>host.Mix.Inputs.Length==2 && host.Mix.Inputs.All(track=>track!=original && track.Received>=3),Info,12000);
        output.WriteLine($"reconnect {time.ElapsedMilliseconds} ms, RTT {second.Rtt} ms");
        host.Mix.Inputs.Single(track=>track.Name=="A").Dismissed=true;
        await Until(()=>one.IsCompleted && host.Mix.Inputs.Length==1,Info);
        Assert.False(first.Retry);
        life.Cancel();
        await Task.WhenAll(one,two,server).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [Fact]
    public async Task WrongKey()
    {
        using var cert=Pair.Create();
        var code=Pair.Code(cert);
        using var life=new CancellationTokenSource(10000);
        Room room=new(),client=new(){Retry=false,Address="127.0.0.1"};
        var server=room.Host(cert,code,life.Token,true);
        bool called=false;
        await client.Join(Pair.Code(cert),"bad",(_,_)=>{called=true;return Task.CompletedTask;},life.Token);
        Assert.False(called);
        Assert.Empty(room.Mix.Inputs);
        Assert.NotEmpty(client.Network);
        life.Cancel();
        await server.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [Fact]
    public void HourSimulation()
    {
        using var life=new CancellationTokenSource();
        var tracks=new[]{new Track("A",new(),3,life),new Track("B",new(),3,life)};
        Mixer mix=new(){Inputs=tracks};
        var pcm=Block(5000);
        byte[] result=new byte[1920];
        for(int index=1;index<=720000;index++)
        {
            foreach(var track in tracks) track.Push(index,pcm);
            mix.Read(result);
        }
        foreach(var track in tracks)
        {
            Assert.Equal(0,track.Overflows);
            Assert.Equal(0,track.Missing);
            Assert.InRange(track.Depth,0,8);
        }
    }

    [Fact]
    public async Task Wasapi()
    {
        using var timeout=new CancellationTokenSource(10000);
        Audio playback=new(),capture=new();
        Room room=new();
        using var sink=new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback,Room.Port));
        using var sender=new Sender(IPAddress.Loopback,System.Security.Cryptography.RandomNumberGenerator.GetBytes(36));
        var player=playback.Run(room,null,timeout.Token);
        var reader=capture.Run(room,sender,timeout.Token);
        string Report()=>$"{playback.Info} {playback.Fault} / {capture.Info} {capture.Fault} packets {room.Sent}";
        await Until(()=>room.Sent>4 && playback.Info.Length>0,Report,4000);
        var track=new Track("tone",new(),3,timeout);
        room.Mix.Inputs=[track];
        short[] tone=Enumerable.Range(0,480).Select(index=>(short)(650*Math.Sin(2*Math.PI*1000*(index/2)/48000))).ToArray();
        var bytes=MemoryMarshal.AsBytes(tone.AsSpan()).ToArray();
        capture.Peak=0;
        for(int index=1;index<=8;index++) track.Push(index,bytes);
        await Until(()=>capture.Peak>.002f,Report,2000);
        output.WriteLine(Report()+" peak "+capture.Peak);
        timeout.Cancel();
        await Task.WhenAll(player,reader).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
