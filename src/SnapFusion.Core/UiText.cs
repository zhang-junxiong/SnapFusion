using System.Text.Json;

namespace SnapFusion;

/// <summary>Only static application labels use this catalogue. Never translate OCR, filenames, notes or commands.</summary>
public static class UiText
{
    private static readonly Lazy<Dictionary<string,string>> English=new(()=>Read("en"));
    private static readonly Lazy<Dictionary<string,string>> Traditional=new(()=>Read("zh-TW"));
    private static Dictionary<string,string> Read(string locale)
    {
        using var file=typeof(UiText).Assembly.GetManifestResourceStream($"SnapFusion.Text.{locale}.json");
        return file is null?[]:JsonSerializer.Deserialize<Dictionary<string,string>>(file)??[];
    }
    public static string Language { get; private set; }="zh-CN";
    public static void Initialize(string language)=>Language=language is "en-US" or "zh-TW"?language:"zh-CN";
    public static string T(string label)
    {
        if(Language=="en-US")return English.Value.GetValueOrDefault(label,label);
        if(Language=="zh-TW")return Traditional.Value.GetValueOrDefault(label,label);
        return label;
    }
}
