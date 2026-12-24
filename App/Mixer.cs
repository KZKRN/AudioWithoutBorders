global using System;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.Runtime.InteropServices;
using NAudio.Wave;

namespace AWB;

internal sealed class Gain
{
    public volatile float Volume = .8f;
    public volatile bool Muted;
}

internal sealed class Track(string name, Gain gain, int baseline, CancellationTokenSource life)
{
    public readonly string Name = name;
    public readonly Gain Gain = gain;
    public volatile int Rtt = -1;
    public volatile float Peak;
    public volatile int Depth;
    readonly int minimum = baseline;
    public volatile int Target = baseline;
    public long Missing, Played, Received, Overflows;
    public long LastPacket;
    public volatile bool Dismissed;
    public void Cut() => life.Cancel();
    const int Capacity = 32;
    readonly short[][] slots = Enumerable.Range(0,Capacity).Select(index=>new short[480]).ToArray();
    readonly long[] tags = new long[Capacity];
    readonly object gate = new();
    long next=1, top;
    int stable, gaps, underruns;
    bool started;
    double cursor, drift;
    readonly float[] current = new float[480];

    public void Push(long sequence, ReadOnlySpan<byte> pcm)
    {
        lock(gate)
        {
            int slot=(int)(sequence & 31);
            if(sequence<next || tags[slot]>=sequence) return;
            if(sequence-next>=Capacity)
            {
                next=sequence-Target+1;
                Overflows++;
                started=false;
            }
            tags[slot]=sequence;
            MemoryMarshal.Cast<byte,short>(pcm).CopyTo(slots[slot]);
            top=Math.Max(top,sequence);
            Depth=(int)(top-next+1);
            Received++;
            LastPacket=Environment.TickCount64;
        }
    }

    bool Fetch()
    {
        if(!Monitor.TryEnter(gate)) return false;
        try
        {
            if(top<next)
            {
                if(started && Environment.TickCount64-LastPacket<25 && ++underruns>=3)
                {
                    Target=Math.Min(10,Target+1);
                    underruns=0;
                }
                started=false;
                stable=0;
                return false;
            }
            if(!started && Depth<Target) return false;
            started=true;
            if(Depth>Target+6)
            {
                next=top-Target+1;
                Overflows++;
            }
            drift=.98*drift+.02*Math.Clamp((top-next-Target+2)*.0003,-.002,.002);
            int slot=(int)(next&31);
            Played++;
            if(tags[slot]!=next)
            {
                Missing++;
                if(++gaps==1)
                    for(int sample=0;sample<480;sample++) current[sample]*=1-sample/480f;
                else Array.Clear(current);
                stable=0;
                Target=Math.Min(10,Target+1);
            }
            else
            {
                gaps=0;
                for(int sample=0;sample<480;sample++) current[sample]=slots[slot][sample]/32768f;
                if(++stable>=1000){ Target=Math.Max(minimum,Target-1); stable=0; }
            }
            next++;
            Depth=(int)(top-next+1);
            return true;
        }
        finally {Monitor.Exit(gate);}
    }

    bool loaded;
    public void Add(Span<float> mix)
    {
        float peak=0, scale=Gain.Muted?0:Gain.Volume;
        for(int offset=0;offset<mix.Length;offset+=2)
        {
            if(!loaded)
            {
                if(!Fetch()) break;
                loaded=true;
            }
            int frame=(int)cursor;
            float fraction=(float)(cursor-frame);
            for(int side=0;side<2;side++)
            {
                int index=frame*2+side;
                float sample=current[index]+fraction*(current[Math.Min(index+2,478+side)]-current[index]);
                peak=Math.Max(peak,Math.Abs(sample));
                mix[offset+side]+=sample*scale;
            }
            cursor+=1+drift;
            if(cursor>=240){cursor-=240;loaded=false;}
        }
        Peak=Math.Max(peak,Peak*.9f);
    }
}

internal sealed class Mixer : IWaveProvider
{
    public volatile Track[] Inputs=[];
    public WaveFormat WaveFormat {get;}=WaveFormat.CreateIeeeFloatWaveFormat(48000,2);
    public int Read(Span<byte> buffer)
    {
        var samples=MemoryMarshal.Cast<byte,float>(buffer);
        samples.Clear();
        foreach(var input in Inputs) input.Add(samples);
        for(int index=0;index<samples.Length;index++) samples[index]=Math.Clamp(samples[index],-1,1);
        return buffer.Length;
    }
}
