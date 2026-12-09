using System.Globalization;
using SerialX.Automation.Cases;
using SerialX.Core;
using SerialX.Core.Framing;
using SerialX.Core.Recorder;

namespace SerialX.Cli;

/// <summary>
/// 无头入口。<c>SerialX.Core</c> 的全部能力都必须能从这里驱动，
/// 因为 agent 与小工具都依赖"不启界面也能验证"这一前提。
/// </summary>
internal static class Program
{
    internal static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        catch (IOException)
        {
            // 输出被重定向到不支持设置编码的宿主时忽略。
        }

        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        try
        {
            return args[0] switch
            {
                "--version" or "-v" => PrintVersion(),
                "--info" => PrintInfo(),
                "--help" or "-h" or "help" => PrintHelpAndReturn(),
                "capture" => RunCapture(args),
                "run" => RunCases(args),
                "replay" => RunReplay(args),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(Invariant($"执行失败：{ex.Message}"));
            return 1;
        }
    }

    private static int PrintVersion()
    {
        Console.WriteLine(Invariant($"{SerialXInfo.ProductName} {SerialXInfo.ContractVersion}"));
        return 0;
    }

    private static int PrintInfo()
    {
        Console.WriteLine(Invariant($"产品：{SerialXInfo.ProductName}"));
        Console.WriteLine(Invariant($"契约版本：{SerialXInfo.ContractVersion}"));
        Console.WriteLine(Invariant($"运行时可执行文件：{Environment.ProcessPath}"));
        Console.WriteLine(Invariant($"目标框架：{Environment.Version}"));
        Console.WriteLine("支持的传输：serial, tcp-client, tcp-server, udp, mqtt, virtual-loopback");
        var framers = Enum.GetNames<FramerKind>();
        Console.WriteLine(Invariant($"支持的分帧：{string.Join(", ", framers)}"));
        return 0;
    }

    private static int PrintHelpAndReturn()
    {
        PrintHelp();
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine(Invariant($"未知参数：{command}"));
        PrintHelp();
        return 2;
    }

    private static int RunCapture(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法：serialx capture info <file.sxcap>");
            Console.Error.WriteLine("       serialx capture convert <in.sxcap> <out> <csv|pcapng|hex>");
            return 2;
        }

        return args[1] switch
        {
            "info" when args.Length >= 3 => CaptureInfo(args[2]),
            "convert" when args.Length >= 5 => CaptureConvert(args[2], args[3], args[4]),
            _ => Unknown("capture " + args[1]),
        };
    }

    private static int CaptureInfo(string path)
    {
        using var reader = new CaptureReader(path);
        Console.WriteLine(Invariant($"文件：{path}"));
        Console.WriteLine(Invariant($"格式版本：{reader.FormatVersion}"));
        Console.WriteLine(Invariant($"帧数：{reader.FrameCount}"));
        Console.WriteLine(Invariant($"会话数：{reader.Sessions.Count}"));
        foreach (CaptureSessionInfo session in reader.Sessions)
            Console.WriteLine(Invariant($"  #{session.Id} {session.Name} — {session.Description}"));
        return 0;
    }

    private static int CaptureConvert(string input, string output, string format)
    {
        if (format is not ("csv" or "pcapng" or "hex"))
        {
            Console.Error.WriteLine(Invariant($"未知导出格式：{format}"));
            return 2;
        }

        using var reader = new CaptureReader(input);
        using FileStream destination = File.Create(output);
        if (format == "csv")
            CaptureExporter.ExportCsv(reader, destination);
        else if (format == "pcapng")
            CaptureExporter.ExportPcapNg(reader, destination);
        else
            CaptureExporter.ExportRawHex(reader, destination);

        Console.WriteLine(Invariant($"已导出：{output}"));
        return 0;
    }

    private static int RunCases(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法：serialx run <case.yaml>");
            return 2;
        }

        string yaml = File.ReadAllText(args[1]);
        IReadOnlyList<CaseDefinition> cases = CaseSuiteParser.Parse(yaml);
        var transport = new ConsoleCaseTransport();
        var runner = new CaseSuiteRunner(transport);
        SuiteRunResult result = runner.RunAsync(cases, args[1], CancellationToken.None)
            .GetAwaiter().GetResult();

        foreach (CaseRunResult item in result.Cases)
        {
            string error = string.IsNullOrEmpty(item.ErrorMessage) ? string.Empty : $" — {item.ErrorMessage}";
            Console.WriteLine(Invariant($"{item.Name}: {item.Status} {item.Duration.TotalMilliseconds:F1} ms{error}"));
        }

        Console.WriteLine(Invariant($"用例：{result.PassedCount}/{result.Cases.Count} 通过，用时 {result.Duration.TotalMilliseconds:F1} ms"));
        return result.PassedCount == result.Cases.Count ? 0 : 1;
    }

    private static int RunReplay(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法：serialx replay <file.sxcap>");
            return 2;
        }

        using var reader = new CaptureReader(args[1]);
        foreach (CaptureFrame frame in reader.ReadAll())
        {
            Console.WriteLine(Invariant(
                $"{frame.TsNs} #{frame.SessionId} {frame.Direction} {Convert.ToHexString(frame.Payload)}"));
        }

        Console.WriteLine(Invariant($"共 {reader.FrameCount} 帧，截断：{reader.WasTruncated}"));
        return 0;
    }

    private static byte[] ParseHex(string text)
    {
        string clean = text.Replace(" ", string.Empty).Replace(",", string.Empty)
            .Replace("0x", string.Empty).Replace("0X", string.Empty);
        if ((clean.Length & 1) != 0)
            throw new FormatException("响应 HEX 必须是偶数长度。");
        return Convert.FromHexString(clean);
    }

    private static string Invariant(string text) => text.ToString(CultureInfo.InvariantCulture);

    private static void PrintHelp()
    {
        Console.WriteLine($"{SerialXInfo.ProductName} — 串口/网络调试工作台（无头入口）");
        Console.WriteLine();
        Console.WriteLine("用法：serialx <命令>");
        Console.WriteLine();
        Console.WriteLine("  --version, -v                 显示版本");
        Console.WriteLine("  --info                        显示运行时与能力清单");
        Console.WriteLine("  --help, -h                    显示本帮助");
        Console.WriteLine("  capture info <file.sxcap>     显示抓包信息");
        Console.WriteLine("  capture convert <in> <out> <csv|pcapng|hex>  转换抓包");
        Console.WriteLine("  run <case.yaml>               执行用例；TX 输出到 stdout，从 stdin 读取响应 HEX");
        Console.WriteLine("  replay <file.sxcap>           逐帧打印抓包");
    }

    private sealed class ConsoleCaseTransport : ICaseTransport
    {
        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            Console.WriteLine(Invariant($"TX {Convert.ToHexString(data.Span)}"));
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            string? line = Console.ReadLine();
            if (line is null)
                return ValueTask.FromResult(Array.Empty<byte>());
            return ValueTask.FromResult(ParseHex(line));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
