using SnapFusion.Ocr;
using SnapFusion.Qr;
using SnapFusion.Scroll;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.Worker;

internal static class Program
{
    private static async Task<int> Main()
    {
        // Reserve stdout exclusively for framing even if a library writes console diagnostics.
        using Stream output = Console.OpenStandardOutput();
        Console.SetOut(TextWriter.Null);
        try
        {
            using Stream input = Console.OpenStandardInput();
            var packet = await WorkerWire.ReadAsync<WorkerRequest>(input);
            var request = packet.Message;
            WorkerResponse response;
            byte[] pixels = [];
            switch (request.Operation)
            {
                case WorkerOperation.Compare:
                    int firstBytes=checked(request.Width*request.Height*4);
                    var comparison=SnapFusion.Compare.ImageDiff.Compare(packet.Pixels.AsMemory(0,firstBytes),request.Width,request.Height,
                        packet.Pixels.AsMemory(firstBytes),request.SecondWidth,request.SecondHeight,request.Comparison!);
                    response=new(true,Width:comparison.Width,Height:comparison.Height,Comparison:comparison.Metrics);pixels=comparison.Bgra32;
                    break;
                case WorkerOperation.ScrollBegin:
                    return await RunScrollAsync(packet, input, output);
                case WorkerOperation.Ocr:
                    using (IOcrProvider provider = request.Language is "en" or "de" ? new TesseractOcrProvider() : new PaddleOcrProvider())
                    {
                        var result = provider.Recognize(new OcrRequest(packet.Pixels, request.Width, request.Height, checked(request.Width * 4), request.Language,
                            request.RetryEmptyLine, request.PadLine, request.LocateCharacters));
                        response = new(true, Lines: result.Lines.Select(line => new TextLine(line.Text, line.Box.X, line.Box.Y, line.Box.Width, line.Box.Height, line.Confidence, line.CharacterEdges)).ToArray());
                    }
                    break;
                case WorkerOperation.DecodeQr:
                    var codes = QrProvider.DecodeLocated(packet.Pixels, request.Width, request.Height)
                        .Select(code => new QrCodeItem(code.Text, code.Bounds is { } b ? new(b.X, b.Y, b.Width, b.Height) : null)).ToArray();
                    response = new(true, QrTexts: codes.Select(c => c.Text).Distinct(StringComparer.Ordinal).ToArray(), QrCodes: codes);
                    break;
                case WorkerOperation.GenerateQr:
                    var image = QrProvider.Generate(request.Text ?? "");
                    response = new(true, Width: image.Width, Height: image.Height); pixels = image.Bgra32;
                    break;
                default: throw new InvalidDataException("INVALID_OPERATION");
            }
            await WorkerWire.WriteAsync(output, response, pixels);
            return 0;
        }
        catch (Exception error)
        {
            string code = error switch
            {
                OcrException ocr => ocr.Code.ToString(),
                ArgumentException or InvalidDataException or System.Text.Json.JsonException => "InvalidInput",
                OutOfMemoryException => "MemoryLimit",
                _ => "ProcessingFailed"
            };
            try { await WorkerWire.WriteAsync(output, new WorkerResponse(false, code), ReadOnlyMemory<byte>.Empty); }
            catch (Exception) { }
            return 2;
        }
    }

    private static async Task<int> RunScrollAsync(WorkerPacket<WorkerRequest> initial, Stream input, Stream output)
    {
        var request = initial.Message;
        var stitcher = new ScrollStitcher(new(initial.Pixels, request.Width, request.Height),
            new ScrollOptions { FixedHeaderRows = request.HeaderRows, FixedFooterRows = request.FooterRows });
        var current = new ScrollUpdate(true, true, request.Width, request.Height, 1, 0,
            request.HeaderRows ?? 0, request.FooterRows ?? 0, "Ready");
        await SendPreviewAsync(stitcher, current, output);
        while (true)
        {
            var packet = await WorkerWire.ReadAsync<WorkerRequest>(input);
            request = packet.Message;
            if (request.Operation is WorkerOperation.ScrollFinish or WorkerOperation.ScrollSnapshot)
            {
                var result = stitcher.Export();
                await WorkerWire.WriteAsync(output, new WorkerResponse(true, Width: result.Width, Height: result.Height, Scroll: current), result.Bgra32);
                if (request.Operation == WorkerOperation.ScrollFinish) return 0;
                continue;
            }
            var appended = request.Operation switch
            {
                WorkerOperation.ScrollAppend when request.Bidirectional => stitcher.TrackViewport(new(packet.Pixels, request.Width, request.Height)),
                WorkerOperation.ScrollAppend => stitcher.Append(new(packet.Pixels, request.Width, request.Height)),
                WorkerOperation.ScrollUndo => stitcher.UndoLastAppend(),
                _ => throw new InvalidDataException("INVALID_SCROLL_OPERATION")
            };
            current = new ScrollUpdate(appended.Status is ScrollAppendStatus.Appended or ScrollAppendStatus.Prepended,
                appended.Status != ScrollAppendStatus.LimitExceeded, appended.Width, appended.Height, appended.AcceptedFrames,
                appended.AddedRows, appended.HeaderRows, appended.FooterRows, appended.Status.ToString(),
                appended.MeanAbsoluteError, appended.ChangedPixelFraction, stitcher.CanUndo, appended.ViewTop);
            await SendPreviewAsync(stitcher, current, output);
        }
    }

    private static Task SendPreviewAsync(ScrollStitcher stitcher, ScrollUpdate update, Stream output)
    {
        var preview = stitcher.Preview();
        return WorkerWire.WriteAsync(output, new WorkerResponse(true, Width: preview.Width, Height: preview.Height, Scroll: update), preview.Bgra32);
    }
}
