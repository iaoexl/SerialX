using System.Globalization;
using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SerialX.Automation.Cases;

/// <summary>用 YamlDotNet 解析用例文件，转换成不含 YAML 细节的可执行模型。</summary>
public static class CaseSuiteParser
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static IReadOnlyList<CaseDefinition> Parse(string yaml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(yaml);
        CaseSuiteDocument document = Deserializer.Deserialize<CaseSuiteDocument>(yaml)
            ?? throw new InvalidDataException("YAML 用例为空。");

        var cases = new List<CaseDefinition>(document.Cases.Count);
        for (int i = 0; i < document.Cases.Count; i++)
        {
            cases.Add(ConvertCase(document.Cases[i]));
        }

        return cases;
    }

    public static IReadOnlyList<CaseDefinition> ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    private static CaseDefinition ConvertCase(CaseDocument source)
    {
        if (string.IsNullOrWhiteSpace(source.Name))
            throw new InvalidDataException("用例缺少 name 字段。");
        if (source.TimeoutMs <= 0)
            throw new InvalidDataException($"用例 {source.Name} 的 timeout_ms 必须为正数。");

        var steps = new List<CaseStep>(source.Steps.Count);
        for (int i = 0; i < source.Steps.Count; i++)
        {
            steps.Add(ConvertStep(source.Steps[i]));
        }

        return new CaseDefinition(source.Name, TimeSpan.FromMilliseconds(source.TimeoutMs), steps);
    }

    private static CaseStep ConvertStep(StepDocument source)
    {
        CaseStepKind kind = source.Kind.Trim().ToLowerInvariant() switch
        {
            "send" => CaseStepKind.Send,
            "expect" => CaseStepKind.Expect,
            "delay" => CaseStepKind.Delay,
            "assert" => CaseStepKind.Assert,
            _ => throw new InvalidDataException($"未知步骤类型：{source.Kind}"),
        };

        byte[] data = ParseHex(source.Hex ?? string.Empty);
        if (data.Length == 0 && !string.IsNullOrEmpty(source.Ascii))
        {
            data = Encoding.ASCII.GetBytes(source.Ascii);
        }

        byte[] expected = ParseHex(source.Expected ?? string.Empty);
        AssertOperator op = source.Op?.Trim().ToLowerInvariant() switch
        {
            "contains" or "contain" => AssertOperator.Contains,
            _ => AssertOperator.Equal,
        };

        return new CaseStep(
            kind,
            data,
            expected,
            TimeSpan.FromMilliseconds(Math.Max(0, source.Ms)),
            op,
            source.Actual ?? "rx");
    }

    private static byte[] ParseHex(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        string clean = text.Replace(" ", string.Empty).Replace("\t", string.Empty)
            .Replace("0x", string.Empty).Replace("0X", string.Empty);
        if ((clean.Length & 1) != 0)
            throw new InvalidDataException($"HEX 字节串长度必须为偶数：{text}");

        var bytes = new byte[clean.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }
}
