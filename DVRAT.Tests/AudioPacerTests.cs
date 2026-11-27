using System.Collections.Generic;
using DVRAT;
using Xunit;

public class AudioPacerTests
{
    private const double PacketMs = 40;

    private static List<uint> Pump(AudioPacer pacer, long nowMs)
    {
        var sent = new List<uint>();
        pacer.Pump(nowMs, (epoch, seq, data) => sent.Add(seq));
        return sent;
    }

    [Fact]
    public void ABurstGoesOutAtThePaceItPlays()
    {
        var pacer = new AudioPacer(PacketMs);
        for (uint seq = 0; seq < 50; seq++)
            pacer.Push(1, seq, new byte[1]);

        Assert.Equal(new List<uint> { 0 }, Pump(pacer, 1000));
        Assert.Empty(Pump(pacer, 1020));
        Assert.Equal(new List<uint> { 1 }, Pump(pacer, 1040));
        Assert.Equal(new List<uint> { 2, 3 }, Pump(pacer, 1120));
    }

    [Fact]
    public void ALateFrameSendsOnlyAFewAtOnce()
    {
        var pacer = new AudioPacer(PacketMs);
        for (uint seq = 0; seq < 50; seq++)
            pacer.Push(1, seq, new byte[1]);
        Pump(pacer, 0);

        Assert.Equal((int)AudioPacer.MaxBurstPackets, Pump(pacer, 2000).Count);
    }

    [Fact]
    public void OnlyTheFirstPushOfAnIdlePacerAsksForAPump()
    {
        var pacer = new AudioPacer(PacketMs);
        Assert.True(pacer.Push(1, 0, new byte[1]));
        Assert.False(pacer.Push(1, 1, new byte[1]));

        Pump(pacer, 0);
        Assert.False(pacer.Pump(40, (e, s, d) => { }));
        Assert.True(pacer.Push(1, 2, new byte[1]));
    }

    [Fact]
    public void AfterRunningEmptyTheNextPacketGoesOutAtOnce()
    {
        var pacer = new AudioPacer(PacketMs);
        pacer.Push(1, 0, new byte[1]);
        Pump(pacer, 0);

        pacer.Push(1, 1, new byte[1]);
        Assert.Equal(new List<uint> { 1 }, Pump(pacer, 5));
    }

    [Fact]
    public void ANewEpochDropsTheOldOnesWaiting()
    {
        var pacer = new AudioPacer(PacketMs);
        for (uint seq = 0; seq < 10; seq++)
            pacer.Push(1, seq, new byte[1]);
        pacer.Push(2, 0, new byte[1]);

        Assert.Equal(1, pacer.Count);
        var sent = new List<uint>();
        pacer.Pump(0, (epoch, seq, data) => sent.Add(epoch));
        Assert.Equal(new List<uint> { 2 }, sent);
    }

    [Fact]
    public void TooMuchWaitingDropsTheOldest()
    {
        var pacer = new AudioPacer(PacketMs);
        int max = (int)(AudioPacer.MaxQueuedSeconds * 1000 / PacketMs);
        for (uint seq = 0; seq < max + 5; seq++)
            pacer.Push(1, seq, new byte[1]);

        Assert.Equal(max, pacer.Count);
        Assert.Equal(new List<uint> { 5 }, Pump(pacer, 0));
    }
}
