using OpenRevelare.Application;
using Xunit;

namespace OpenRevelare.Tests;

public sealed class RuntimeMemoryPolicyTests
{
    private const long GiB = 1L << 30, M = 1L << 20;

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(8 * GiB, 0)]
    [InlineData(12 * GiB - 1, 0)]
    [InlineData(12 * GiB, 1)]
    [InlineData(16 * GiB, 1)]
    [InlineData(24 * GiB - 1, 1)]
    [InlineData(24 * GiB, 2)]
    [InlineData(32 * GiB, 2)]
    public void All_limits_change_at_the_exact_tier_boundary(long total, int tier)
    {
        MemoryLimits[] auto =
        [
            new(192*M,16*M,0,0,40*M,2,128*M,128*M,0,0,2,2,2048*M,false,0,false),
            new(448*M,32*M,64*M,1,48*M,3,256*M,192*M,1,500,3,4,2048*M,true,32*M,false),
            new(768*M,64*M,96*M,2,48*M,3,512*M,256*M,2,350,4,6,3072*M,true,32*M,false)
        ];
        MemoryLimits[] high =
        [
            new(256*M,32*M,64*M,1,48*M,3,128*M,128*M,1,500,2,3,2048*M,true,32*M,false),
            new(640*M,64*M,96*M,2,48*M,3,384*M,256*M,2,350,4,6,2048*M,true,32*M,false),
            new(1024*M,64*M,128*M,2,64*M,3,512*M,256*M,2,350,6,8,2048*M,true,32*M,false)
        ];
        Assert.Equal(auto[tier], RuntimeMemoryPolicy.Resolve(MemoryProfile.Auto, total));
        Assert.Equal(high[tier], RuntimeMemoryPolicy.Resolve(MemoryProfile.HighPerformance, total));
        Assert.Equal(new MemoryLimits(128*M,16*M,0,0,40*M,2,0,0,0,0,1,1,2048*M,false,0,true),
            RuntimeMemoryPolicy.Resolve(MemoryProfile.LowMemory, total));
    }
}
