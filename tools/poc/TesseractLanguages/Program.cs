using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tesseract;
internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        if(args.Length==3&&args[0]=="--native-versions")
        {
            try{NativeVersionProbe.Run(args[1],args[2]);return 0;}
            catch(Exception e)when(e is not OutOfMemoryException){Console.Error.WriteLine("POC_NATIVE_METADATA_FAILED");return 2;}
        }
        string directory=Path.GetFullPath(args[0]);string output=Path.GetFullPath(args[1]);
        if(Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())throw new IOException("POC_OUTPUT_NOT_EMPTY");Directory.CreateDirectory(output);var results=new List<object>();var checks=new Dictionary<string,bool>();string? failure=null;
        try
        {
            Run("eng",new[]{"SnapFusion English OCR 2026","Offline language model switch","Numbers 0123456789 and symbols + ="});
            Run("deu",new[]{"Überprüfung der Sprache","Größe, Straße und fünf Bücher","Offline ohne Datenübertragung"});
            Run("eng",new[]{"Switch back to English","Clipboard contents stay private"});
            bool missing=false;try{using var bad=new TesseractEngine(Path.Combine(directory,"tessdata"),"missing",EngineMode.LstmOnly);}catch(TesseractException){missing=true;}
            checks["missing-model-rejected"]=missing;
        }
        catch(Exception e){failure=e.ToString();}
        using var process=Process.GetCurrentProcess();
        File.WriteAllText(Path.Combine(output,"report.json"),JsonSerializer.Serialize(new{checks,results,failure,peakWorkingSet=process.PeakWorkingSet64,passed=failure is null&&checks.Count==4&&checks.Values.All(x=>x)},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null&&checks.Count==4&&checks.Values.All(x=>x)?0:1;
        void Run(string language,string[] expected)
        {
            var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){
                dc.DrawRectangle(Brushes.White,null,new System.Windows.Rect(0,0,1100,330));for(int i=0;i<expected.Length;i++)dc.DrawText(new FormattedText(expected[i],CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),36,Brushes.Black,1),new System.Windows.Point(30,30+i*90));}
            var bitmap=new RenderTargetBitmap(1100,330,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var memory=new MemoryStream();png.Save(memory);
            var timer=Stopwatch.StartNew();using var engine=new TesseractEngine(Path.Combine(directory,"tessdata"),language,EngineMode.LstmOnly);
            double loadMs=timer.Elapsed.TotalMilliseconds;using var pix=Pix.LoadFromMemory(memory.ToArray());timer.Restart();using var page=engine.Process(pix,PageSegMode.Auto);
            string[] actual=page.GetText().Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
            checks[$"{results.Count}-{language}-exact-text"]=expected.SequenceEqual(actual);
            results.Add(new{language,expected,actual,loadMs,inferenceMs=timer.Elapsed.TotalMilliseconds,confidence=page.GetMeanConfidence()});
        }
    }
}


