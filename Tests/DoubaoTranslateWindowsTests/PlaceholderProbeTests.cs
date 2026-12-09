using System;
using System.Linq;
using System.Threading.Tasks;
using DoubaoTranslate;
using DoubaoTranslateCore;
using Xunit;
using Xunit.Abstractions;

namespace DoubaoTranslateWindowsTests;

/// <summary>仅在显式设置环境变量时用合成文本请求真实服务；结果仅供评估，不能证明长期可靠性。</summary>
public sealed class PlaceholderProbeTests
{
    private readonly ITestOutputHelper output;
    public PlaceholderProbeTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public async Task ProbeMarkerPreservationWhenExplicitlyEnabled()
    {
        if (Environment.GetEnvironmentVariable("DOUBAO_RUN_MARKER_PROBE") != "1") return;
        var cases = new[]
        {
            ("Please read <b0>the <b1>important guide</b1></b0> before continuing.", "zh"),
            ("请先阅读<b0>包含<b1>重要链接</b1>的指南</b0>，然后继续。", "en"),
        };
        var markers = new[] { "<b0>", "<b1>", "</b1>", "</b0>" };
        foreach (var service in TranslationServiceExtensions.AllCases)
        {
            foreach (var (text, target) in cases)
            {
                for (var round = 1; round <= 2; round++)
                try
                {
                    var result = await TranslationAPI.Shared.TranslateAsync(new TranslationRequest(text, null, target, service));
                    var translated = result.TranslatedText;
                    var positions = markers.Select(marker => translated.IndexOf(marker, StringComparison.Ordinal)).ToArray();
                    var preserved = positions.All(position => position >= 0) && positions.SequenceEqual(positions.OrderBy(position => position)) &&
                        markers.All(marker => translated.IndexOf(marker, StringComparison.Ordinal) == translated.LastIndexOf(marker, StringComparison.Ordinal));
                    var counts = markers.Select(marker => translated.Split(new[] { marker }, StringSplitOptions.None).Length - 1);
                    output.WriteLine($"{service} → {target} 第 {round} 次: markers_preserved={preserved}, counts={string.Join(",", counts)}");
                }
                catch (Exception error)
                {
                    output.WriteLine($"{service} → {target} 第 {round} 次: request_failed={error.GetType().Name}");
                }
            }
        }
    }
}
