using System.Text;
using Messy.Tools;

namespace Messy.Tests.Tools;

/// <summary>
/// How setup points Rider at the repo's .NET (#442, <see cref="RiderSettings"/>): the one entry set in Rider's personal
/// settings for the solution, every other entry and the file's layout kept, a file it can't read the layout of left
/// alone.
/// </summary>
public sealed class RiderSettingsTests
{
    private const string Header =
        """<wpf:ResourceDictionary xml:space="preserve" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:s="clr-namespace:System;assembly=mscorlib" xmlns:ss="urn:shemas-jetbrains-com:settings-storage-xaml" xmlns:wpf="http://schemas.microsoft.com/winfx/2006/xaml/presentation">""";

    private const string Footer = "</wpf:ResourceDictionary>";

    private const string Cli = "/home/someone/Messy/.dotnet/dotnet";

    // As Rider writes them: a user's unit-test session, and a recent path.
    private const string Session =
        """<s:String x:Key="/Default/Environment/UnitTesting/UnitTestSessionStore/Sessions/=0b2/@EntryIndexedValue">&lt;SessionState Name="All tests" /&gt;</s:String>""";

    private const string Recent =
        """<s:Boolean x:Key="/Default/Environment/Hierarchy/Build/BuildTool/RecentDotNetCliExePaths/=_002Fusr_002Fbin_002Fdotnet/@EntryIndexedValue">True</s:Boolean>""";

    private static string Entry(string path) => $"<s:String x:Key=\"{RiderSettings.DotNetCliKey}\">{path}</s:String>";

    [Fact]
    public void A_missing_file_is_created_with_the_entry_alone_in_rider_s_layout()
    {
        Assert.Equal($"{Header}\n\t{Entry(Cli)}{Footer}", RiderSettings.WithDotNetCli((string?)null, Cli));
    }

    [Fact]
    public void The_entry_s_value_is_replaced_and_every_other_entry_kept()
    {
        var file = $"{Header}\n\t{Entry("/usr/bin/dotnet")}\n\t{Recent}\n\t{Session}{Footer}";

        Assert.Equal(
            $"{Header}\n\t{Entry(Cli)}\n\t{Recent}\n\t{Session}{Footer}",
            RiderSettings.WithDotNetCli(file, Cli)
        );
    }

    [Fact]
    public void A_file_without_the_entry_gets_it_last()
    {
        var file = $"{Header}\n\t{Session}{Footer}";

        Assert.Equal($"{Header}\n\t{Session}\n\t{Entry(Cli)}{Footer}", RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void A_file_with_windows_line_endings_keeps_them()
    {
        var file = $"{Header}\r\n\t{Session}{Footer}";

        Assert.Equal(
            $"{Header}\r\n\t{Session}\r\n\t{Entry(@"C:\Messy\.dotnet\dotnet.exe")}{Footer}",
            RiderSettings.WithDotNetCli(file, @"C:\Messy\.dotnet\dotnet.exe")
        );
    }

    [Fact]
    public void The_path_is_escaped_as_xml()
    {
        Assert.Equal(
            $"{Header}\n\t{Entry(@"C:\R&amp;D\Messy\.dotnet\dotnet.exe")}{Footer}",
            RiderSettings.WithDotNetCli((string?)null, @"C:\R&D\Messy\.dotnet\dotnet.exe")
        );
    }

    [Fact]
    public void Writing_the_same_path_again_changes_nothing()
    {
        var file = $"{Header}\n\t{Session}\n\t{Entry(Cli)}{Footer}";

        Assert.Equal(file, RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void A_file_without_its_closing_tag_is_left_alone()
    {
        Assert.Null(RiderSettings.WithDotNetCli($"{Header}\n\t{Session}", Cli));
    }

    [Fact]
    public void An_entry_under_the_key_that_isn_t_a_string_is_left_alone()
    {
        var file =
            $"{Header}\n\t<s:Boolean x:Key=\"{RiderSettings.DotNetCliKey}\">True</s:Boolean>\n\t{Session}{Footer}";

        Assert.Null(RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void A_self_closing_entry_under_the_key_is_left_alone_with_the_entry_after_it()
    {
        var file = $"{Header}\n\t<s:String x:Key=\"{RiderSettings.DotNetCliKey}\" />\n\t{Session}{Footer}";

        Assert.Null(RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void An_entry_with_another_attribute_after_the_key_is_left_alone()
    {
        var file =
            $"{Header}\n\t<s:String x:Key=\"{RiderSettings.DotNetCliKey}\" ss:Other=\"1\">/usr/bin/dotnet</s:String>"
            + $"\n\t{Session}{Footer}";

        Assert.Null(RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void A_value_holding_windows_line_endings_doesn_t_change_the_file_s_own()
    {
        var multiline = Session.Replace("&lt;SessionState", "&lt;SessionState\r\n", StringComparison.Ordinal);
        var file = $"{Header}\n\t{multiline}{Footer}";

        Assert.Equal($"{Header}\n\t{multiline}\n\t{Entry(Cli)}{Footer}", RiderSettings.WithDotNetCli(file, Cli));
    }

    [Fact]
    public void A_file_with_a_byte_order_mark_keeps_it()
    {
        var file = Bytes($"{Header}\n\t{Session}{Footer}", bom: true);

        Assert.Equal(
            Bytes($"{Header}\n\t{Session}\n\t{Entry(Cli)}{Footer}", bom: true),
            RiderSettings.WithDotNetCli(file, Cli)
        );
    }

    [Fact]
    public void A_file_without_a_byte_order_mark_gets_none()
    {
        var file = Bytes($"{Header}\n\t{Session}{Footer}", bom: false);

        Assert.Equal(
            Bytes($"{Header}\n\t{Session}\n\t{Entry(Cli)}{Footer}", bom: false),
            RiderSettings.WithDotNetCli(file, Cli)
        );
    }

    [Fact]
    public void A_new_file_has_a_byte_order_mark_as_rider_writes_it()
    {
        Assert.Equal(
            Bytes($"{Header}\n\t{Entry(Cli)}{Footer}", bom: true),
            RiderSettings.WithDotNetCli((byte[]?)null, Cli)
        );
    }

    [Fact]
    public void A_file_that_isn_t_utf8_is_left_alone()
    {
        byte[] file = [.. Bytes($"{Header}\n\t", bom: true), 0xFF, 0xFE, .. Bytes(Footer, bom: false)];

        Assert.Null(RiderSettings.WithDotNetCli(file, Cli));
    }

    private static byte[] Bytes(string text, bool bom) =>
        [.. bom ? Encoding.UTF8.Preamble : [], .. new UTF8Encoding(false).GetBytes(text)];
}
