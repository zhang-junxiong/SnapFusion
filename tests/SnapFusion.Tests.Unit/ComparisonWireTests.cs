using System.Buffers.Binary;
using System.Text.Json;
using SnapFusion.Compare;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Tests.Unit;

public sealed class ComparisonWireTests
{
    [Fact]
    public async Task PairPacketsRoundTripWithoutConfusingTheTwoImageDimensions()
    {
        var request=new WorkerRequest(WorkerOperation.Compare,2,1,SecondWidth:1,SecondHeight:2,Comparison:new());
        byte[] pixels=Enumerable.Range(0,16).Select(x=>(byte)x).ToArray();using var stream=new MemoryStream();
        await WorkerWire.WriteAsync(stream,request,pixels,TestContext.Current.CancellationToken);stream.Position=0;
        var result=await WorkerWire.ReadAsync<WorkerRequest>(stream,TestContext.Current.CancellationToken);Assert.Equal(request,result.Message);Assert.Equal(pixels,result.Pixels);
    }
    [Fact]
    public async Task InvalidOptionsAreRejectedFromTheHeaderBeforeAttemptingToReadPixels()
    {
        byte[] header=JsonSerializer.SerializeToUtf8Bytes(new WorkerRequest(WorkerOperation.Compare,1,1,SecondWidth:1,SecondHeight:1,Comparison:new((ComparisonMode)999)));
        byte[] length=new byte[8];BinaryPrimitives.WriteInt32LittleEndian(length,header.Length);BinaryPrimitives.WriteInt32LittleEndian(length.AsSpan(4),8);
        using var stream=new MemoryStream();stream.Write(length);stream.Write(header);stream.Position=0;
        await Assert.ThrowsAsync<ArgumentException>(()=>WorkerWire.ReadAsync<WorkerRequest>(stream,TestContext.Current.CancellationToken));
        Assert.Equal(stream.Length,stream.Position);
    }
    [Fact]
    public void IncorrectCombinedPayloadLengthIsRejected()
    {
        var request=new WorkerRequest(WorkerOperation.Compare,2,2,SecondWidth:2,SecondHeight:2,Comparison:new());
        Assert.Throws<InvalidDataException>(()=>WorkerWire.ValidateComparison(request,16));
        Assert.Throws<InvalidDataException>(()=>WorkerWire.ValidateComparison(request with{Comparison=null},32));
    }
}
