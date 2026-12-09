using System.Globalization;
using System.Net;
using System.Text;
using SerialX.Automation.Cases;

namespace SerialX.Automation.Report;

/// <summary>生成自包含 HTML 报告：内联样式，不引用任何外部 CDN。</summary>
public static class HtmlReportWriter
{
    public static string Render(SuiteRunResult suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        var html = new StringBuilder();
        html.AppendLine("<!DOCTYPE html>");
        html.AppendLine("<html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        html.AppendLine("<title>SerialX 用例报告</title>");
        html.AppendLine("<style>body{font-family:system-ui,sans-serif;margin:24px;color:#222}");
        html.AppendLine("table{border-collapse:collapse;width:100%}th,td{border:1px solid #ddd;padding:6px 8px;text-align:left}");
        html.AppendLine("th{background:#f4f4f4}.pass{color:#18794e}.fail{color:#c62828}.timeout{color:#b26a00}");
        html.AppendLine(".diff{font-family:monospace;font-size:12px;color:#555}</style></head><body>");
        html.AppendLine("<h1>SerialX 用例报告</h1>");
        html.AppendLine(CultureInfo.InvariantCulture, $"<p>来源：{Encode(suite.SourcePath)}</p>");
        html.AppendLine(CultureInfo.InvariantCulture, $"<p>用例 {suite.Cases.Count} 条，通过 {suite.PassedCount}，失败/超时 {suite.FailedCount}，总耗时 {suite.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture)} s</p>");
        html.AppendLine("<table><thead><tr><th>用例</th><th>状态</th><th>耗时 (ms)</th><th>步骤详情</th></tr></thead><tbody>");

        for (int i = 0; i < suite.Cases.Count; i++)
        {
            CaseRunResult testCase = suite.Cases[i];
            string cssClass = testCase.Status switch
            {
                CaseStatus.Passed => "pass",
                CaseStatus.Timeout => "timeout",
                _ => "fail",
            };
            string label = testCase.Status switch
            {
                CaseStatus.Passed => "通过",
                CaseStatus.Timeout => "超时",
                _ => "失败",
            };

            html.Append("<tr><td>").Append(Encode(testCase.Name)).Append("</td>")
                .Append("<td class=\"").Append(cssClass).Append("\">").Append(label).Append("</td>")
                .Append("<td>").Append(testCase.Duration.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture))
                .Append("</td><td>");

            for (int s = 0; s < testCase.Steps.Count; s++)
            {
                StepResult step = testCase.Steps[s];
                html.Append("<div>").Append(Encode(step.Kind.ToString()))
                    .Append(" 帧 ").Append(step.FrameIndex.ToString(CultureInfo.InvariantCulture))
                    .Append('：').Append(Encode(step.Detail)).Append("</div>");
                if (step.Expected is not null || step.Actual is not null)
                {
                    html.Append("<div class=\"diff\">期望 ")
                        .Append(Encode(FormatHex(step.Expected)))
                        .Append("　实际 ")
                        .Append(Encode(FormatHex(step.Actual)))
                        .Append("</div>");
                }
            }

            if (!string.IsNullOrEmpty(testCase.ErrorMessage))
            {
                html.Append("<div class=\"diff\">").Append(Encode(testCase.ErrorMessage)).Append("</div>");
            }

            html.AppendLine("</td></tr>");
        }

        html.AppendLine("</tbody></table></body></html>");
        return html.ToString();
    }

    public static void Write(SuiteRunResult suite, Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        using var writer = new StreamWriter(output, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
        writer.Write(Render(suite));
        writer.Flush();
    }

    public static void WriteToFile(SuiteRunResult suite, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(suite, stream);
    }

    private static string FormatHex(byte[]? bytes) =>
        bytes is null || bytes.Length == 0 ? "—" : Convert.ToHexString(bytes);

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
