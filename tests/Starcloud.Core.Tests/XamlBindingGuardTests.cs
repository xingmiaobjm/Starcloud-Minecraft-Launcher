using System.Xml.Linq;
using Xunit;

namespace Starcloud.Core.Tests;

// Avalonia Binding defaults to OneWay. Preserve the original streaming regression
// checks using the migrated properties; production rendering is also exercised by
// Starcloud.App.Tests/NovaChatRuntimeTests.
public class XamlBindingGuardTests
{
    [Fact]
    public void Mutable_chat_bindings_never_use_OneTime()
    {
        var document = ReadChat();
        var bindings = document.Descendants().Attributes().Where(a => a.Value.Contains("{Binding "));
        Assert.NotEmpty(bindings);
        Assert.DoesNotContain(bindings, a => a.Value.Contains("Mode=OneTime"));
        Assert.DoesNotContain(document.Descendants().Attributes(), a => a.Value.Contains("{x:Bind "));
    }

    [Fact]
    public void Streaming_content_pending_indicator_and_plan_buttons_observe_live_properties()
    {
        var document = ReadChat();
        var body = Assert.Single(document.Descendants().Where(e => e.Name.LocalName == "SelectableTextBlock"));
        Assert.Equal("{Binding HasContent}", body.Attribute("IsVisible")?.Value);
        Assert.Contains(body.Attributes(), a => a.Name.LocalName == "NovaMarkdown.Text" && a.Value == "{Binding Content}");
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "ProgressBar" && e.Attribute("IsVisible")?.Value == "{Binding IsPending}");
        Assert.Contains(document.Descendants(), e => e.Attribute("IsVisible")?.Value == "{Binding HasPlan}");
        Assert.Contains(document.Descendants(), e => e.Attribute("IsVisible")?.Value == "{Binding IsPlanPending}");
        Assert.Contains(document.Descendants(), e => e.Name.LocalName == "TextBlock" && e.Attribute("Text")?.Value == "{Binding PlanStateText}");
    }

    [Fact]
    public void Tool_status_has_its_own_live_row_outside_the_message_body()
    {
        var document = ReadChat();
        var status = Assert.Single(document.Descendants().Where(e => e.Attribute("Text")?.Value == "{Binding ToolStatus}"));
        Assert.Equal("{Binding HasToolStatus}", status.Attribute("IsVisible")?.Value);
        var runtime = File.ReadAllText(FindAppFile(Path.Combine("Services", "NovaRuntime.cs")));
        Assert.Contains("reply!.ToolStatus =", runtime);
        Assert.DoesNotContain("""Content += $"\n→""", runtime);
    }

    private static XDocument ReadChat() => XDocument.Load(FindAppFile(Path.Combine("Views", "Controls", "NovaChatView.xaml")));
    private static string FindAppFile(string relative)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Starcloud.App", relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("The migrated launcher source was not found.", relative);
    }
}
